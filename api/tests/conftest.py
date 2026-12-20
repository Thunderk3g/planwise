"""Test fixtures.

Tests need the compose `postgres` (with Planwise roles created by its init script) and `valkey`.
Each test session creates a fresh `planwise_test` database, applies deploy/postgres/database.sql
and runs the real migrations, then connects as the application role.

Environment (defaults suit `docker compose run api-test`):
  TEST_PG_HOST, TEST_PG_PORT, POSTGRES_SUPERUSER_PASSWORD, PLANWISE_OWNER_PASSWORD,
  PLANWISE_APP_PASSWORD, PLANWISE_BACKUP_PASSWORD, VALKEY_URL
"""

from __future__ import annotations

import os
from collections.abc import Callable, Iterator
from pathlib import Path

import psycopg
import pytest
from fastapi import FastAPI
from fastapi.testclient import TestClient
from redis import Redis
from sqlalchemy.orm import Session

from app.config import Settings
from app.db import Database
from app.main import create_app
from app.migrate import migrate

REPO_ROOT = Path(__file__).resolve().parents[2]
DATABASE_SQL = Path(
    os.environ.get("PLANWISE_DATABASE_SQL", REPO_ROOT / "deploy" / "postgres" / "database.sql")
)
TEST_DB = os.environ.get("TEST_DB", "planwise_test")

PG_HOST = os.environ.get("TEST_PG_HOST", "postgres")
PG_PORT = int(os.environ.get("TEST_PG_PORT", "5432"))
SUPERUSER = os.environ.get("POSTGRES_USER", "postgres")
SUPERUSER_PASSWORD = os.environ.get("POSTGRES_SUPERUSER_PASSWORD", "dev-superuser")
OWNER_PASSWORD = os.environ.get("PLANWISE_OWNER_PASSWORD", "dev-owner")
APP_PASSWORD = os.environ.get("PLANWISE_APP_PASSWORD", "dev-app")
BACKUP_PASSWORD = os.environ.get("PLANWISE_BACKUP_PASSWORD", "dev-backup")
VALKEY_URL = os.environ.get("VALKEY_URL", "redis://valkey:6379/15")
ATTACHMENTS_DIR = os.environ.get("TEST_ATTACHMENTS_DIR", "/tmp/planwise-test-attachments")
MEETINGS_DIR = os.environ.get("TEST_MEETINGS_DIR", "/tmp/planwise-test-meetings")
# TRUNCATE ... CASCADE empties everything else
APP_TABLES = "users, projects, job_runs, project_groups, teams, clients"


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
        "planwise_env": "test",
        "postgres_host": PG_HOST,
        "postgres_port": PG_PORT,
        "postgres_db": TEST_DB,
        "planwise_app_password": APP_PASSWORD,
        "planwise_owner_password": OWNER_PASSWORD,
        "valkey_url": VALKEY_URL,
        "planwise_tz": "Asia/Kathmandu",
        "planwise_secret_key": "test-secret-key-0123456789",
        "fast_password_hashing": True,
        "attachments_dir": ATTACHMENTS_DIR,
        "meetings_dir": MEETINGS_DIR,
        "disk_min_free_bytes": 1024,
        "disk_min_free_ratio": 0.0,
    }
    values.update(overrides)
    return Settings(**values)  # type: ignore[arg-type]


@pytest.fixture(scope="session", autouse=True)
def settings() -> Iterator[Settings]:
    """Creates and migrates the test database once per session (autouse: every test needs it)."""
    with psycopg.connect(superuser_conninfo("postgres"), autocommit=True) as conn:
        conn.execute(f'DROP DATABASE IF EXISTS "{TEST_DB}" WITH (FORCE)')
        conn.execute(f'CREATE DATABASE "{TEST_DB}" OWNER planwise_owner')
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
def _licence_in_force(monkeypatch: pytest.MonkeyPatch) -> None:
    """The licence (app.licence) has fixed dates; tests run as if on a day inside them, so the
    suite keeps passing after the licence ends. test_licence.py moves this clock itself."""
    from datetime import date

    from app import licence

    monkeypatch.setattr(licence, "today", lambda tz: date(2026, 6, 15))


@pytest.fixture(autouse=True)
def _clean_database() -> Iterator[None]:
    """Every test starts with empty tables and an empty Valkey test database."""
    yield
    with psycopg.connect(role_conninfo("planwise_owner", OWNER_PASSWORD), autocommit=True) as conn:
        conn.execute(f"TRUNCATE {APP_TABLES} CASCADE")  # type: ignore[arg-type]
    connection = Redis.from_url(VALKEY_URL)
    connection.flushdb()
    connection.close()


@pytest.fixture
def app(settings: Settings) -> FastAPI:
    return create_app(settings)


@pytest.fixture
def client(app: FastAPI) -> Iterator[TestClient]:
    with TestClient(app, base_url="https://testserver") as test_client:
        yield test_client


@pytest.fixture
def db(database: Database) -> Iterator[Session]:
    """A session for arranging test data; commit explicitly."""
    with database.session() as session:
        yield session


@pytest.fixture
def valkey() -> Iterator[Redis]:
    connection = Redis.from_url(VALKEY_URL)
    connection.flushdb()
    yield connection
    connection.flushdb()
    connection.close()


@pytest.fixture
def authed(database: Database) -> Callable[..., TestClient]:
    """Factory: a TestClient for `app`, signed in as an ordinary user, sending the CSRF token."""
    from tests.helpers import PASSWORD, make_user

    with database.session() as session:
        user = make_user(session, "tester@example.com", "Tester")
        email = user.email

    def make(app: FastAPI, **kwargs: object) -> TestClient:
        client = TestClient(app, base_url="https://testserver", **kwargs)  # type: ignore[arg-type]
        response = client.post("/api/v1/auth/login", json={"email": email, "password": PASSWORD})
        assert response.status_code == 200, response.text
        client.headers["X-CSRF-Token"] = response.json()["csrf_token"]
        return client

    return make
