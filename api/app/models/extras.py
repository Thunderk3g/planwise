"""Teams, project pages, task followers, custom fields and workflow rules."""

from __future__ import annotations

import uuid
from datetime import datetime
from typing import Any

from sqlalchemy import (
    Boolean,
    CheckConstraint,
    ForeignKey,
    ForeignKeyConstraint,
    Index,
    Integer,
    SmallInteger,
    Text,
    UniqueConstraint,
    text,
)
from sqlalchemy.dialects.postgresql import JSONB
from sqlalchemy.orm import Mapped, mapped_column

from app.models.base import Base, created_at_column, in_list, updated_at_column, uuid_pk

FIELD_KINDS = ("text", "number", "date", "select")
RULE_TRIGGERS = ("created", "status_changed")
RULE_ACTIONS = ("notify_user", "assign_user", "set_priority")


class Team(Base):
    """People grouped by department, so a whole team can be added to a project at once."""

    __tablename__ = "teams"
    __table_args__ = (Index("uq_teams_lower_name", text("lower(name)"), unique=True),)

    id: Mapped[uuid.UUID] = uuid_pk()
    name: Mapped[str] = mapped_column(Text)
    description: Mapped[str] = mapped_column(Text, server_default=text("''"))
    created_at: Mapped[datetime] = created_at_column()


class TeamMember(Base):
    __tablename__ = "team_members"

    team_id: Mapped[uuid.UUID] = mapped_column(
        ForeignKey("teams.id", ondelete="CASCADE"), primary_key=True
    )
    user_id: Mapped[uuid.UUID] = mapped_column(
        ForeignKey("users.id", ondelete="CASCADE"), primary_key=True, index=True
    )


class Page(Base):
    """A project article (wiki page), written in Markdown."""

    __tablename__ = "pages"
    __table_args__ = (UniqueConstraint("project_id", "id"),)

    id: Mapped[uuid.UUID] = uuid_pk()
    project_id: Mapped[uuid.UUID] = mapped_column(ForeignKey("projects.id"), index=True)
    title: Mapped[str] = mapped_column(Text)
    body_md: Mapped[str] = mapped_column(Text, server_default=text("''"))
    created_by: Mapped[uuid.UUID | None] = mapped_column(ForeignKey("users.id"))
    updated_by: Mapped[uuid.UUID | None] = mapped_column(ForeignKey("users.id"))
    created_at: Mapped[datetime] = created_at_column()
    updated_at: Mapped[datetime] = updated_at_column()


class IssueFollower(Base):
    """Someone who asked to be told about changes to a task."""

    __tablename__ = "issue_followers"
    __table_args__ = (
        ForeignKeyConstraint(["project_id", "issue_id"], ["issues.project_id", "issues.id"]),
    )

    project_id: Mapped[uuid.UUID] = mapped_column()
    issue_id: Mapped[uuid.UUID] = mapped_column(primary_key=True)
    user_id: Mapped[uuid.UUID] = mapped_column(
        ForeignKey("users.id", ondelete="CASCADE"), primary_key=True, index=True
    )
    created_at: Mapped[datetime] = created_at_column()


class CustomField(Base):
    """A project's own field on tasks. Values live in `issues.custom_fields`."""

    __tablename__ = "custom_fields"
    __table_args__ = (
        UniqueConstraint("project_id", "id"),
        CheckConstraint(in_list("kind", FIELD_KINDS), name="kind"),
        Index(
            "uq_custom_fields_project_id_lower_name", "project_id", text("lower(name)"), unique=True
        ),
    )

    id: Mapped[uuid.UUID] = uuid_pk()
    project_id: Mapped[uuid.UUID] = mapped_column(ForeignKey("projects.id"))
    name: Mapped[str] = mapped_column(Text)
    kind: Mapped[str] = mapped_column(Text, server_default=text("'text'"))
    options: Mapped[list[Any]] = mapped_column(JSONB, server_default=text("'[]'::jsonb"))
    position: Mapped[int] = mapped_column(Integer, server_default=text("0"))
    created_at: Mapped[datetime] = created_at_column()


class WorkflowRule(Base):
    """When a task is created or reaches a status, do one thing (notify, assign, set priority)."""

    __tablename__ = "workflow_rules"
    __table_args__ = (
        UniqueConstraint("project_id", "id"),
        CheckConstraint(in_list("trigger", RULE_TRIGGERS), name="trigger"),
        CheckConstraint(in_list("action", RULE_ACTIONS), name="action"),
    )

    id: Mapped[uuid.UUID] = uuid_pk()
    project_id: Mapped[uuid.UUID] = mapped_column(ForeignKey("projects.id"), index=True)
    name: Mapped[str] = mapped_column(Text)
    trigger: Mapped[str] = mapped_column(Text)
    # For "status_changed": only when the task reaches this status (null: any status).
    to_status_id: Mapped[uuid.UUID | None] = mapped_column()
    action: Mapped[str] = mapped_column(Text)
    action_user_id: Mapped[uuid.UUID | None] = mapped_column(ForeignKey("users.id"))
    action_priority: Mapped[int | None] = mapped_column(SmallInteger)
    is_active: Mapped[bool] = mapped_column(Boolean, server_default=text("true"))
    created_by: Mapped[uuid.UUID | None] = mapped_column(ForeignKey("users.id"))
    created_at: Mapped[datetime] = created_at_column()
    updated_at: Mapped[datetime] = updated_at_column()
