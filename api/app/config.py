"""Application settings. Every secret comes from the environment (architecture.md 9.1)."""

from __future__ import annotations

from functools import lru_cache
from typing import Literal
from zoneinfo import ZoneInfo, ZoneInfoNotFoundError

from pydantic import Field, SecretStr, field_validator
from pydantic_settings import BaseSettings, SettingsConfigDict
from sqlalchemy.engine import URL

UPLOAD_LIMIT_BYTES = 26 * 1024 * 1024  # 25 MB file plus multipart overhead
DEFAULT_BODY_LIMIT_BYTES = 1024 * 1024


class Settings(BaseSettings):
    model_config = SettingsConfigDict(extra="ignore", frozen=True)

    taskhub_env: Literal["production", "development", "test"] = "production"
    taskhub_version: str = "dev"
    taskhub_tz: str = "UTC"
    log_level: Literal["DEBUG", "INFO", "WARNING", "ERROR"] = "INFO"

    postgres_host: str = "postgres"
    postgres_port: int = 5432
    postgres_db: str = "taskhub"
    taskhub_app_password: SecretStr
    taskhub_owner_password: SecretStr | None = None

    valkey_url: str = "redis://valkey:6379/0"

    db_pool_size: int = Field(default=5, ge=1, le=20)
    db_max_overflow: int = Field(default=2, ge=0, le=20)

    body_limit_bytes: int = DEFAULT_BODY_LIMIT_BYTES
    upload_body_limit_bytes: int = UPLOAD_LIMIT_BYTES

    worker_heartbeat_file: str = "/tmp/taskhub-worker-heartbeat"  # noqa: S108 - container-private tmpfs

    @field_validator("taskhub_tz")
    @classmethod
    def _valid_timezone(cls, value: str) -> str:
        try:
            ZoneInfo(value)
        except (ZoneInfoNotFoundError, ValueError) as exc:
            raise ValueError(f"unknown time zone {value!r}") from exc
        return value

    @property
    def tz(self) -> ZoneInfo:
        return ZoneInfo(self.taskhub_tz)

    def _url(self, user: str, password: SecretStr) -> URL:
        return URL.create(
            "postgresql+psycopg",
            username=user,
            password=password.get_secret_value(),
            host=self.postgres_host,
            port=self.postgres_port,
            database=self.postgres_db,
        )

    @property
    def app_database_url(self) -> URL:
        return self._url("taskhub_app", self.taskhub_app_password)

    @property
    def owner_database_url(self) -> URL:
        if self.taskhub_owner_password is None:
            raise RuntimeError("TASKHUB_OWNER_PASSWORD is required to run migrations")
        return self._url("taskhub_owner", self.taskhub_owner_password)


@lru_cache(maxsize=1)
def get_settings() -> Settings:
    return Settings()  # type: ignore[call-arg]  # values come from the environment
