"""Test fixtures.

Tests need the compose `postgres` (with TaskHub roles created by its init script) and `valkey`.
Each test session creates a fresh `taskhub_test` database, applies deploy/postgres/database.sql
and runs the real migrations, then connects as the application role.

Environment (defaults suit `docker compose run api-test`):
  TEST_PG_HOST, TEST_PG_PORT, POSTGRES_SUPERUSER_PASSWORD, TASKHUB_OWNER_PASSWORD,
  TASKHUB_APP_PASSWORD, TASKHUB_BACKUP_PASSWORD, VALKEY_URL
"""

from __future__ import annotations

import os
from collections.abc import Iterator
from pathlib import Path

import psycopg
import pytest
from fastapi import FastAPI
from fastapi.testclient import TestClient
from redis import Redis
from sqlalchemy import text

from app.config import Settings
from app.db import Database
from app.main import create_app
from app.migrate import migrate

REPO_ROOT = Path(__file__).resolve().parents[2]
DATABASE_SQL = Path(
    os.environ.get("TASKHUB_DATABASE_SQL", REPO_ROOT / "deploy" / "postgres" / "database.sql")
)
TEST_DB = "taskhub_test"

PG_HOST = os.environ.get("TEST_PG_HOST", "postgres")
PG_PORT = int(os.environ.get("TEST_PG_PORT", "5432"))
SUPERUSER = os.environ.get("POSTGRES_USER", "postgres")
SUPERUSER_PASSWORD = os.environ.get("POSTGRES_SUPERUSER_PASSWORD", "dev-superuser")
OWNER_PASSWORD = os.environ.get("TASKHUB_OWNER_PASSWORD", "dev-owner")
APP_PASSWORD = os.environ.get("TASKHUB_APP_PASSWORD", "dev-app")
BACKUP_PASSWORD = os.environ.get("TASKHUB_BACKUP_PASSWORD", "dev-backup")
VALKEY_URL = os.environ.get("VALKEY_URL", "redis://valkey:6379/15")


def superuser_conninfo(dbname: str) -> str:
    return psycopg.conninfo.make_conninfo(
        host=PG_HOST, port=PG_PORT, user=SUPERUSER, password=SUPERUSER_PASSWORD, dbname=dbname
    )


def role_conninfo(role: str, password: str) -> str:
    return psycopg.conninfo.make_conninfo(
        host=PG_HOST, port=PG_PORT, user=role, password=password, dbname=TEST_DB
    )


def make_settings(**overrides: object) -> Settings:
    values: dict[str, object] = {
        "taskhub_env": "test",
        "postgres_host": PG_HOST,
        "postgres_port": PG_PORT,
        "postgres_db": TEST_DB,
        "taskhub_app_password": APP_PASSWORD,
        "taskhub_owner_password": OWNER_PASSWORD,
        "valkey_url": VALKEY_URL,
        "taskhub_tz": "Asia/Kathmandu",
    }
    values.update(overrides)
    return Settings(**values)  # type: ignore[arg-type]


@pytest.fixture(scope="session", autouse=True)
def settings() -> Iterator[Settings]:
    """Creates and migrates the test database once per session (autouse: every test needs it)."""
    with psycopg.connect(superuser_conninfo("postgres"), autocommit=True) as conn:
        conn.execute(f'DROP DATABASE IF EXISTS "{TEST_DB}" WITH (FORCE)')
        conn.execute(f'CREATE DATABASE "{TEST_DB}" OWNER taskhub_owner')
    with psycopg.connect(superuser_conninfo(TEST_DB), autocommit=True) as conn:
        conn.execute(DATABASE_SQL.read_text(encoding="utf-8"))  # type: ignore[arg-type]
    test_settings = make_settings()
    migrate(test_settings.owner_database_url)
    yield test_settings


@pytest.fixture(scope="session")
def database(settings: Settings) -> Iterator[Database]:
    db = Database(settings)
    yield db
    db.dispose()


@pytest.fixture(autouse=True)
def _clean_job_runs(request: pytest.FixtureRequest) -> Iterator[None]:
    yield
    if "database" in request.fixturenames:
        db: Database = request.getfixturevalue("database")
        with db.session() as session, session.begin():
            session.execute(text("DELETE FROM job_runs"))


@pytest.fixture
def app(settings: Settings) -> FastAPI:
    return create_app(settings)


@pytest.fixture
def client(app: FastAPI) -> Iterator[TestClient]:
    with TestClient(app) as test_client:
        yield test_client


@pytest.fixture
def valkey() -> Iterator[Redis]:
    connection = Redis.from_url(VALKEY_URL)
    connection.flushdb()
    yield connection
    connection.flushdb()
    connection.close()
