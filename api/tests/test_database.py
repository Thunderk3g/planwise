"""Database roles, locale, collation and migrations (B1, B2, M11)."""

from __future__ import annotations

import json
import random
import string
from pathlib import Path
from unittest.mock import MagicMock

import psycopg
import pytest
from alembic.script import ScriptDirectory
from sqlalchemy import create_engine, text
from sqlalchemy.exc import TimeoutError as PoolTimeout
from sqlalchemy.pool import NullPool

from alembic import command
from app.config import Settings
from app.db import Database
from app.migrate import (
    CollationMismatchError,
    ConnectionBudgetError,
    alembic_config,
    check_collation,
    check_connection_budget,
    migrate,
)
from tests.conftest import APP_PASSWORD, BACKUP_PASSWORD, make_settings, role_conninfo

SAMPLES = json.loads((Path(__file__).parent / "data" / "search_samples.json").read_text("utf-8"))
BASE62 = string.digits + string.ascii_uppercase + string.ascii_lowercase


def test_app_role_cannot_change_schema_or_truncate() -> None:
    with psycopg.connect(role_conninfo("planwise_app", APP_PASSWORD), autocommit=True) as conn:
        with pytest.raises(psycopg.errors.InsufficientPrivilege):
            conn.execute("CREATE TABLE sneaky (id int)")
        with pytest.raises(psycopg.errors.InsufficientPrivilege):
            conn.execute("TRUNCATE job_runs")
        with pytest.raises(psycopg.errors.InsufficientPrivilege):
            conn.execute("DROP TABLE job_runs")
        conn.execute("INSERT INTO job_runs (job, period_key, status) VALUES ('t', 'p', 'ok')")
        conn.execute("DELETE FROM job_runs WHERE job = 't'")


def test_app_role_has_limits() -> None:
    with psycopg.connect(role_conninfo("planwise_app", APP_PASSWORD)) as conn:
        assert conn.execute("SHOW statement_timeout").fetchone() == ("15s",)
        assert conn.execute("SHOW idle_in_transaction_session_timeout").fetchone() == ("1min",)


def test_backup_role_reads_all_and_writes_only_job_runs() -> None:
    with psycopg.connect(
        role_conninfo("planwise_backup", BACKUP_PASSWORD), autocommit=True
    ) as conn:
        conn.execute("SELECT count(*) FROM alembic_version")
        conn.execute(
            "INSERT INTO job_runs (job, period_key, status) VALUES ('backup', 'x', 'running')"
        )
        conn.execute("UPDATE job_runs SET status = 'ok' WHERE job = 'backup'")
        with pytest.raises(psycopg.errors.InsufficientPrivilege):
            conn.execute("DELETE FROM job_runs")
        with pytest.raises(psycopg.errors.InsufficientPrivilege):
            conn.execute("UPDATE alembic_version SET version_num = 'x'")


def test_devanagari_trigrams(database: Database) -> None:
    with database.session() as session:
        trigrams = session.execute(text("SELECT show_trgm('कार्यक्रम')")).scalar_one()
        similarity = session.execute(
            text("SELECT word_similarity('कार्यक्रम', 'नयाँ कार्यक्रमको तयारी')")
        ).scalar_one()
    assert len(trigrams) >= 5
    assert similarity > 0.8


@pytest.mark.parametrize("sample", SAMPLES["samples"], ids=lambda s: s["text"][:20])
def test_simple_tsvector_splits_words(database: Database, sample: dict[str, object]) -> None:
    with database.session() as session:
        rows = session.execute(
            text("SELECT token FROM ts_debug('simple', :t) WHERE array_length(lexemes, 1) > 0"),
            {"t": sample["text"]},
        ).scalars()
        tokens = [t.lower() for t in rows]
    assert tokens == sample["tokens"]


def test_rank_sorts_the_same_in_python_and_postgres(database: Database) -> None:
    rng = random.Random(42)
    keys = sorted({"".join(rng.choices(BASE62, k=rng.randint(1, 8))) for _ in range(2000)})
    shuffled = keys[:]
    rng.shuffle(shuffled)
    with database.session() as session:
        db_sorted = (
            session.execute(
                text('SELECT k FROM unnest(CAST(:keys AS text[])) AS k ORDER BY k COLLATE "C"'),
                {"keys": shuffled},
            )
            .scalars()
            .all()
        )
        default_sorted = (
            session.execute(
                text("SELECT k FROM unnest(CAST(:keys AS text[])) AS k ORDER BY k"),
                {"keys": shuffled},
            )
            .scalars()
            .all()
        )
    assert db_sorted == keys
    # Documents B1: the database's default collation does NOT sort ranks like Python.
    assert default_sorted != keys


def test_collation_check_passes_on_fresh_database(settings: Settings) -> None:
    engine = create_engine(settings.owner_database_url, poolclass=NullPool)
    with engine.connect() as conn:
        check_collation(conn)
    engine.dispose()


def test_collation_check_refuses_changed_version() -> None:
    conn = MagicMock()
    conn.execute.return_value.one.return_value = ("2.36", "2.41")
    with pytest.raises(CollationMismatchError, match="REINDEX"):
        check_collation(conn)


def sized(workers: int, pool: int, overflow: int) -> Settings:
    return make_settings(api_workers=workers, db_pool_size=pool, db_max_overflow=overflow)


def allows(max_connections: int, kept_for_superuser: int = 3) -> MagicMock:
    conn = MagicMock()
    conn.execute.return_value.one.return_value = (max_connections, kept_for_superuser)
    return conn


def test_the_connection_budget_counts_every_pool() -> None:
    # 2 API processes x (5 + 2), the worker's 3, 2 for a migration run and 2 for the backup.
    assert sized(2, 5, 2).database_connections == 14 + 3 + 2 + 2
    assert sized(4, 5, 2).database_connections == 28 + 7
    assert sized(4, 8, 4).database_connections == 48 + 7


def test_the_shipped_and_the_documented_sizes_fit_their_max_connections() -> None:
    check_connection_budget(allows(40), sized(2, 5, 2))  # as shipped: 21 of 37
    check_connection_budget(allows(40), sized(4, 5, 2))  # four processes alone: 35 of 37
    check_connection_budget(allows(60), sized(4, 5, 2))  # docs/scaling.md, 200 people
    check_connection_budget(allows(37 + 3), sized(3, 8, 2))  # exactly full: 30 + 7 = 37


def test_more_connections_than_postgres_allows_is_refused_with_the_sum() -> None:
    with pytest.raises(ConnectionBudgetError) as refused:
        check_connection_budget(allows(40), sized(4, 8, 4))
    message = str(refused.value)
    assert "4 x (8 + 4) = 48 for the API, plus 7 for the worker" in message
    assert "up to 55 database connections" in message
    assert "Postgres allows 37 (max_connections=40, less 3 kept for the superuser)" in message
    assert "raise POSTGRES_MAX_CONNECTIONS to at least 58" in message
    check_connection_budget(allows(58), sized(4, 8, 4))
    with pytest.raises(ConnectionBudgetError):
        check_connection_budget(allows(57), sized(4, 8, 4))
    with pytest.raises(ConnectionBudgetError):  # one more than fits
        check_connection_budget(allows(40), sized(3, 8, 3))


def test_the_connection_budget_reads_the_server_and_stops_a_migration(settings: Settings) -> None:
    engine = create_engine(settings.owner_database_url, poolclass=NullPool)
    with engine.connect() as conn:
        limit = int(conn.execute(text("SHOW max_connections")).scalar_one())
        check_connection_budget(conn, sized(2, 5, 2))
        too_many = sized(32, 20, 20)
        assert too_many.database_connections > limit
        with pytest.raises(ConnectionBudgetError, match=f"max_connections={limit}"):
            check_connection_budget(conn, too_many)
    engine.dispose()
    with pytest.raises(ConnectionBudgetError):
        migrate(too_many.owner_database_url, too_many)
    migrate(settings.owner_database_url, sized(2, 5, 2))  # fits: the migrations run (a no-op)


def test_the_api_pool_overflows_and_the_workers_pool_does_not(
    settings: Settings, monkeypatch: pytest.MonkeyPatch
) -> None:
    monkeypatch.setattr("app.db.POOL_WAIT_SECONDS", 0.2)
    api = Database(settings.model_copy(update={"db_pool_size": 1, "db_max_overflow": 1}))
    worker = Database(settings, pool_size=2, max_overflow=0)
    try:
        for database, most in ((api, 2), (worker, 2)):
            held = [database.engine.connect() for _ in range(most)]
            with pytest.raises(PoolTimeout):
                database.engine.connect()
            for conn in held:
                conn.close()
    finally:
        api.dispose()
        worker.dispose()


def test_migrations_single_head_and_idempotent(settings: Settings) -> None:
    config = alembic_config(settings.owner_database_url)
    assert len(ScriptDirectory.from_config(config).get_heads()) == 1
    migrate(settings.owner_database_url)  # second run is a no-op
    command.check(config)  # models and migrations agree


def test_owner_url_required_for_migrations(settings: Settings) -> None:
    with pytest.raises(RuntimeError, match="PLANWISE_OWNER_PASSWORD"):
        _ = settings.model_copy(update={"planwise_owner_password": None}).owner_database_url
