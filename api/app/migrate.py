"""One-shot migration entry point: `python -m app.migrate`.

1. Refuse to run if the OS collation library changed since the database was created (B2),
   because text indexes may then be silently wrong.
2. Refuse to run if the sizing settings ask for more database connections than Postgres
   allows (architecture.md 3.2): the API would start, and fail when it is busiest.
3. `alembic upgrade head`, in one transaction, as planwise_owner.
"""

from __future__ import annotations

import logging
import sys
from pathlib import Path

from alembic.config import Config
from sqlalchemy import Connection, create_engine, text
from sqlalchemy.engine import URL
from sqlalchemy.pool import NullPool

from alembic import command
from app.config import OTHER_CONNECTIONS, Settings, get_settings
from app.logging import configure_logging

logger = logging.getLogger("planwise.migrate")

ALEMBIC_INI = Path(__file__).resolve().parent.parent / "alembic.ini"


class CollationMismatchError(RuntimeError):
    pass


def check_collation(conn: Connection) -> None:
    row = conn.execute(
        text(
            "SELECT datcollversion, pg_database_collation_actual_version(oid) "
            "FROM pg_database WHERE datname = current_database()"
        )
    ).one()
    recorded, actual = row
    if recorded is not None and actual is not None and recorded != actual:
        raise CollationMismatchError(
            f"The database collation version changed from {recorded} to {actual} "
            "(the Postgres image's OS library was updated). Text indexes may be wrong. "
            "Follow 'Collation version changed' in docs/ops.md: REINDEX DATABASE, then "
            "ALTER DATABASE ... REFRESH COLLATION VERSION, then run migrate again."
        )


class ConnectionBudgetError(RuntimeError):
    pass


def check_connection_budget(conn: Connection, settings: Settings) -> None:
    """API_WORKERS x (DB_POOL_SIZE + DB_MAX_OVERFLOW), plus the worker, a migration run and
    the backup, must fit in what Postgres gives to ordinary roles: max_connections less the
    connections it keeps back for the superuser."""
    limit, kept_back = conn.execute(
        text(
            "SELECT current_setting('max_connections')::int, "
            "current_setting('superuser_reserved_connections')::int "
            "+ coalesce(current_setting('reserved_connections', true), '0')::int"
        )
    ).one()
    wanted = settings.database_connections
    if wanted <= limit - kept_back:
        return
    api = wanted - OTHER_CONNECTIONS
    raise ConnectionBudgetError(
        f"The sizing settings ask for up to {wanted} database connections: "
        f"API_WORKERS x (DB_POOL_SIZE + DB_MAX_OVERFLOW) = {settings.api_workers} x "
        f"({settings.db_pool_size} + {settings.db_max_overflow}) = {api} for the API, plus "
        f"{OTHER_CONNECTIONS} for the worker, migrations and the backup. Postgres allows "
        f"{limit - kept_back} (max_connections={limit}, less {kept_back} kept for the "
        f"superuser). In .env, raise POSTGRES_MAX_CONNECTIONS to at least "
        f"{wanted + kept_back}, or lower API_WORKERS, DB_POOL_SIZE or DB_MAX_OVERFLOW "
        "(docs/scaling.md, Database connections)."
    )


def alembic_config(url: URL) -> Config:
    config = Config(str(ALEMBIC_INI))
    config.set_main_option("script_location", str(ALEMBIC_INI.parent / "alembic"))
    config.attributes["url"] = url
    return config


def migrate(url: URL, settings: Settings | None = None) -> None:
    """With `settings`, the connection budget is checked too (the entry point does)."""
    engine = create_engine(url, poolclass=NullPool)
    try:
        with engine.connect() as conn:
            check_collation(conn)
            if settings is not None:
                check_connection_budget(conn, settings)
    finally:
        engine.dispose()
    command.upgrade(alembic_config(url), "head")


def main() -> int:  # pragma: no cover - process entry point, exercised by the compose stack
    settings = get_settings()
    configure_logging(settings.log_level)
    try:
        migrate(settings.owner_database_url, settings)
    except CollationMismatchError as exc:
        logger.error(str(exc))
        return 2
    except ConnectionBudgetError as exc:
        logger.error(str(exc))
        return 3
    except Exception:
        logger.exception("migration failed; the previous release keeps running")
        return 1
    logger.info("migrations up to date")
    return 0


if __name__ == "__main__":  # pragma: no cover
    sys.exit(main())
