from __future__ import annotations

from typing import Any

from sqlalchemy import DateTime, MetaData, func, text
from sqlalchemy.dialects.postgresql import UUID
from sqlalchemy.orm import DeclarativeBase, MappedColumn, mapped_column

# Stable constraint names so migrations and `alembic check` stay predictable.
NAMING_CONVENTION = {
    "ix": "ix_%(table_name)s_%(column_0_N_name)s",
    "uq": "uq_%(table_name)s_%(column_0_N_name)s",
    "ck": "ck_%(table_name)s_%(constraint_name)s",
    "fk": "fk_%(table_name)s_%(column_0_N_name)s_%(referred_table_name)s",
    "pk": "pk_%(table_name)s",
}

ROLES = ("viewer", "member", "admin")
STATUS_CATEGORIES = ("todo", "in_progress", "done")
ISSUE_TYPES = ("task", "bug", "story", "epic")


class Base(DeclarativeBase):
    metadata = MetaData(naming_convention=NAMING_CONVENTION)


def uuid_pk() -> MappedColumn[Any]:
    return mapped_column(
        UUID(as_uuid=True), primary_key=True, server_default=text("gen_random_uuid()")
    )


def created_at_column() -> MappedColumn[Any]:
    return mapped_column(DateTime(timezone=True), server_default=func.now())


def updated_at_column() -> MappedColumn[Any]:
    return mapped_column(DateTime(timezone=True), server_default=func.now(), onupdate=func.now())


def in_list(column: str, values: tuple[str, ...]) -> str:
    return f"{column} IN ({', '.join(repr(v) for v in values)})"


__all__ = [
    "ISSUE_TYPES",
    "ROLES",
    "STATUS_CATEGORIES",
    "Base",
    "created_at_column",
    "in_list",
    "updated_at_column",
    "uuid_pk",
]
