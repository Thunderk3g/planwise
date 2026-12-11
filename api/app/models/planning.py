"""Planning: phases, task lists, task dependencies and time logs.

A task (an `issues` row) sits in a task list; a task list may sit in a phase. Composite
foreign keys keep every reference inside one project (architecture.md 5, B4).
"""

from __future__ import annotations

import uuid
from datetime import date, datetime, time
from decimal import Decimal

from sqlalchemy import (
    Boolean,
    CheckConstraint,
    Date,
    DateTime,
    ForeignKey,
    ForeignKeyConstraint,
    Index,
    Integer,
    Numeric,
    Text,
    Time,
    UniqueConstraint,
    text,
)
from sqlalchemy.orm import Mapped, mapped_column

from app.models.base import Base, created_at_column, in_list, updated_at_column, uuid_pk

APPROVAL_STATES = ("pending", "approved", "rejected")


class Phase(Base):
    """A milestone: a named stretch of a project with an owner and dates."""

    __tablename__ = "phases"
    __table_args__ = (UniqueConstraint("project_id", "id"),)

    id: Mapped[uuid.UUID] = uuid_pk()
    project_id: Mapped[uuid.UUID] = mapped_column(ForeignKey("projects.id"), index=True)
    name: Mapped[str] = mapped_column(Text)
    owner_id: Mapped[uuid.UUID | None] = mapped_column(ForeignKey("users.id"))
    start_date: Mapped[date | None] = mapped_column(Date)
    end_date: Mapped[date | None] = mapped_column(Date)
    position: Mapped[int] = mapped_column(Integer, server_default=text("0"))
    created_at: Mapped[datetime] = created_at_column()
    updated_at: Mapped[datetime] = updated_at_column()


class TaskList(Base):
    __tablename__ = "task_lists"
    __table_args__ = (
        UniqueConstraint("project_id", "id"),
        ForeignKeyConstraint(["project_id", "phase_id"], ["phases.project_id", "phases.id"]),
        Index(None, "phase_id"),
    )

    id: Mapped[uuid.UUID] = uuid_pk()
    project_id: Mapped[uuid.UUID] = mapped_column(ForeignKey("projects.id"), index=True)
    phase_id: Mapped[uuid.UUID | None] = mapped_column()
    name: Mapped[str] = mapped_column(Text)
    position: Mapped[int] = mapped_column(Integer, server_default=text("0"))
    created_at: Mapped[datetime] = created_at_column()
    updated_at: Mapped[datetime] = updated_at_column()


class IssueDependency(Base):
    """Finish-to-start: the successor should not start before the predecessor is done."""

    __tablename__ = "issue_dependencies"
    __table_args__ = (
        ForeignKeyConstraint(
            ["project_id", "predecessor_id"],
            ["issues.project_id", "issues.id"],
            name="fk_issue_dependencies_predecessor_issues",
        ),
        ForeignKeyConstraint(
            ["project_id", "successor_id"],
            ["issues.project_id", "issues.id"],
            name="fk_issue_dependencies_successor_issues",
        ),
        CheckConstraint("predecessor_id <> successor_id", name="not_self"),
        Index(None, "successor_id"),
        Index(None, "project_id"),
    )

    project_id: Mapped[uuid.UUID] = mapped_column()
    predecessor_id: Mapped[uuid.UUID] = mapped_column(primary_key=True)
    successor_id: Mapped[uuid.UUID] = mapped_column(primary_key=True)
    created_at: Mapped[datetime] = created_at_column()


class TimeLog(Base):
    """Hours a person worked on a task on one day."""

    __tablename__ = "time_logs"
    __table_args__ = (
        UniqueConstraint("project_id", "id"),
        ForeignKeyConstraint(["project_id", "issue_id"], ["issues.project_id", "issues.id"]),
        CheckConstraint("hours > 0 AND hours <= 24", name="hours"),
        CheckConstraint(in_list("approval", APPROVAL_STATES), name="approval"),
        CheckConstraint(
            "end_time IS NULL OR (start_time IS NOT NULL AND end_time > start_time)",
            name="work_times",
        ),
        Index(None, "issue_id"),
        Index(None, "user_id", "log_date"),
        Index(None, "project_id", "approval"),
        # Home page hours and the activity log (migration 0010, docs/scaling.md).
        Index(
            "ix_time_logs_project_id_log_date",
            "project_id",
            "log_date",
            postgresql_include=["hours", "approval"],
        ),
        Index(None, "created_at"),
        Index(None, "decided_at", postgresql_where=text("decided_at IS NOT NULL")),
    )

    id: Mapped[uuid.UUID] = uuid_pk()
    project_id: Mapped[uuid.UUID] = mapped_column(ForeignKey("projects.id"))
    issue_id: Mapped[uuid.UUID] = mapped_column()
    user_id: Mapped[uuid.UUID] = mapped_column(ForeignKey("users.id"))
    log_date: Mapped[date] = mapped_column(Date)
    # When the work was done on that day, if the person said (both optional; the end needs a start).
    start_time: Mapped[time | None] = mapped_column(Time)
    end_time: Mapped[time | None] = mapped_column(Time)
    hours: Mapped[Decimal] = mapped_column(Numeric(5, 2))
    is_billable: Mapped[bool] = mapped_column(Boolean, server_default=text("true"))
    note: Mapped[str] = mapped_column(Text, server_default=text("''"))
    approval: Mapped[str] = mapped_column(Text, server_default=text("'pending'"))
    decided_by: Mapped[uuid.UUID | None] = mapped_column(ForeignKey("users.id"))
    decided_at: Mapped[datetime | None] = mapped_column(DateTime(timezone=True))
    created_at: Mapped[datetime] = created_at_column()
    updated_at: Mapped[datetime] = updated_at_column()
