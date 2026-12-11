"""Projects, their groups, members, statuses, labels and sprints."""

from __future__ import annotations

import uuid
from datetime import date, datetime
from typing import Any

from sqlalchemy import (
    Boolean,
    CheckConstraint,
    Date,
    DateTime,
    ForeignKey,
    Index,
    Integer,
    Text,
    UniqueConstraint,
    text,
)
from sqlalchemy.dialects.postgresql import JSONB
from sqlalchemy.orm import Mapped, mapped_column

from app.models.base import (
    ROLES,
    STATUS_CATEGORIES,
    Base,
    created_at_column,
    in_list,
    updated_at_column,
    uuid_pk,
)

PROJECT_KEY_PATTERN = "^[A-Z][A-Z0-9]{1,9}$"


class ProjectGroup(Base):
    """A way to classify projects: by client, region or department."""

    __tablename__ = "project_groups"
    __table_args__ = (Index("uq_project_groups_lower_name", text("lower(name)"), unique=True),)

    id: Mapped[uuid.UUID] = uuid_pk()
    name: Mapped[str] = mapped_column(Text)
    created_at: Mapped[datetime] = created_at_column()


class Project(Base):
    __tablename__ = "projects"
    __table_args__ = (
        CheckConstraint(f"key ~ '{PROJECT_KEY_PATTERN}'", name="key_format"),
        CheckConstraint("done_window_days BETWEEN 1 AND 365", name="done_window"),
        Index(None, "group_id"),
        Index(None, "owner_id"),
    )

    id: Mapped[uuid.UUID] = uuid_pk()
    key: Mapped[str] = mapped_column(Text, unique=True)
    name: Mapped[str] = mapped_column(Text)
    description: Mapped[str] = mapped_column(Text, server_default=text("''"))
    is_archived: Mapped[bool] = mapped_column(Boolean, server_default=text("false"))
    sprints_enabled: Mapped[bool] = mapped_column(Boolean, server_default=text("false"))
    story_points_enabled: Mapped[bool] = mapped_column(Boolean, server_default=text("false"))
    done_window_days: Mapped[int] = mapped_column(Integer, server_default=text("14"))
    next_issue_number: Mapped[int] = mapped_column(Integer, server_default=text("1"))
    owner_id: Mapped[uuid.UUID | None] = mapped_column(ForeignKey("users.id"))
    group_id: Mapped[uuid.UUID | None] = mapped_column(
        ForeignKey("project_groups.id", ondelete="SET NULL")
    )
    start_date: Mapped[date | None] = mapped_column(Date)
    end_date: Mapped[date | None] = mapped_column(Date)
    # Strict: tasks can't be scheduled outside the project's start and end dates.
    is_strict: Mapped[bool] = mapped_column(Boolean, server_default=text("false"))
    # Tabs switched off for this project, as {"gantt": false}. Missing means on.
    modules: Mapped[dict[str, Any]] = mapped_column(JSONB, server_default=text("'{}'::jsonb"))
    template_key: Mapped[str | None] = mapped_column(Text)
    created_by: Mapped[uuid.UUID | None] = mapped_column(ForeignKey("users.id"))
    created_at: Mapped[datetime] = created_at_column()
    updated_at: Mapped[datetime] = updated_at_column()
    # A service desk appears in the help portal and receives tickets (docs/ticketing.md).
    service_desk_enabled: Mapped[bool] = mapped_column(Boolean, server_default=text("false"))
    portal_intro: Mapped[str] = mapped_column(Text, server_default=text("''"))
    # The client an implementation project is for (docs/support-operations.md).
    client_id: Mapped[uuid.UUID | None] = mapped_column(
        ForeignKey("clients.id", ondelete="SET NULL"), index=True
    )


class ProjectMember(Base):
    __tablename__ = "project_members"
    __table_args__ = (CheckConstraint(in_list("role", ROLES), name="role"),)

    project_id: Mapped[uuid.UUID] = mapped_column(ForeignKey("projects.id"), primary_key=True)
    user_id: Mapped[uuid.UUID] = mapped_column(
        ForeignKey("users.id", ondelete="CASCADE"), primary_key=True, index=True
    )
    role: Mapped[str] = mapped_column(Text)
    created_at: Mapped[datetime] = created_at_column()


class Status(Base):
    __tablename__ = "statuses"
    __table_args__ = (
        UniqueConstraint("project_id", "id"),
        CheckConstraint(in_list("category", STATUS_CATEGORIES), name="category"),
        Index("uq_statuses_project_id_lower_name", "project_id", text("lower(name)"), unique=True),
    )

    id: Mapped[uuid.UUID] = uuid_pk()
    project_id: Mapped[uuid.UUID] = mapped_column(ForeignKey("projects.id"))
    name: Mapped[str] = mapped_column(Text)
    category: Mapped[str] = mapped_column(Text)
    position: Mapped[int] = mapped_column(Integer)
    created_at: Mapped[datetime] = created_at_column()
    updated_at: Mapped[datetime] = updated_at_column()


class Label(Base):
    __tablename__ = "labels"
    __table_args__ = (
        UniqueConstraint("project_id", "id"),
        Index("uq_labels_project_id_lower_name", "project_id", text("lower(name)"), unique=True),
    )

    id: Mapped[uuid.UUID] = uuid_pk()
    project_id: Mapped[uuid.UUID] = mapped_column(ForeignKey("projects.id"))
    name: Mapped[str] = mapped_column(Text)
    color: Mapped[str] = mapped_column(Text, server_default=text("'gray'"))
    created_at: Mapped[datetime] = created_at_column()


class Sprint(Base):
    __tablename__ = "sprints"
    __table_args__ = (
        UniqueConstraint("project_id", "id"),
        CheckConstraint(in_list("state", ("planned", "active", "completed")), name="state"),
        CheckConstraint("(state = 'completed') = (completed_at IS NOT NULL)", name="completed"),
        Index(
            "uq_sprints_one_active",
            "project_id",
            unique=True,
            postgresql_where=text("state = 'active'"),
        ),
    )

    id: Mapped[uuid.UUID] = uuid_pk()
    project_id: Mapped[uuid.UUID] = mapped_column(ForeignKey("projects.id"))
    name: Mapped[str] = mapped_column(Text)
    goal: Mapped[str] = mapped_column(Text, server_default=text("''"))
    state: Mapped[str] = mapped_column(Text, server_default=text("'planned'"))
    start_date: Mapped[date | None] = mapped_column(Date)
    end_date: Mapped[date | None] = mapped_column(Date)
    started_at: Mapped[datetime | None] = mapped_column(DateTime(timezone=True))
    completed_at: Mapped[datetime | None] = mapped_column(DateTime(timezone=True))
    created_at: Mapped[datetime] = created_at_column()
    updated_at: Mapped[datetime] = updated_at_column()
