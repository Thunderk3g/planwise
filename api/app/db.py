"""Database engine and sessions. One `Database` per process."""

from __future__ import annotations

from fastapi import Request
from sqlalchemy import Engine, create_engine, text
from sqlalchemy.orm import Session, sessionmaker

from app.config import Settings

POOL_WAIT_SECONDS = 10


class Database:
    def __init__(
        self,
        settings: Settings,
        *,
        pool_size: int | None = None,
        max_overflow: int | None = None,
    ) -> None:
        """DB_POOL_SIZE and DB_MAX_OVERFLOW size the API's pool; other callers name theirs."""
        self.engine: Engine = create_engine(
            settings.app_database_url,
            pool_size=pool_size or settings.db_pool_size,
            max_overflow=settings.db_max_overflow if max_overflow is None else max_overflow,
            # A request that cannot get a connection in this time is told the server is busy
            # (core/middleware.py). The library's default, 30 s, is longer than people wait.
            pool_timeout=POOL_WAIT_SECONDS,
            pool_pre_ping=True,
            pool_recycle=1800,
            connect_args={"connect_timeout": 5, "application_name": "planwise"},
        )
        self._sessions = sessionmaker(bind=self.engine, expire_on_commit=False)

    def session(self) -> Session:
        return self._sessions()

    def ping(self) -> None:
        with self.engine.connect() as conn:
            conn.execute(text("SELECT 1"))

    def dispose(self) -> None:
        self.engine.dispose()


def get_database(request: Request) -> Database:
    return request.app.state.db
