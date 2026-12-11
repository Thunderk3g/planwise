"""Issues, their labels, history, comments and attachments.

Composite foreign keys make cross-project references impossible (architecture.md 5, B4).
"""

from __future__ import annotations

import uuid
from datetime import date, datetime
from decimal import Decimal
from typing import Any

from sqlalchemy import (
    BigInteger,
    Boolean,
    CheckConstraint,
    Computed,
    Date,
    DateTime,
    ForeignKey,
    ForeignKeyConstraint,
    Index,
    Integer,
    Numeric,
    SmallInteger,
    Text,
    UniqueConstraint,
    text,
)
from sqlalchemy.dialects.postgresql import JSONB, TSVECTOR
from sqlalchemy.orm import Mapped, mapped_column

from app.models.base import (
    ISSUE_TYPES,
    Base,
    created_at_column,
    in_list,
    updated_at_column,
    uuid_pk,
)

# Titles may contain zero-width joiners (Devanagari); they are dropped before indexing.
_TITLE = "translate(title, E'\\u200c\\u200d', '')"
SEARCH_VECTOR_SQL = (
    f"setweight(to_tsvector('simple'::regconfig, {_TITLE}), 'A') || "
    "setweight(to_tsvector('simple'::regconfig, search_body), 'B') || "
    f"setweight(to_tsvector('english'::regconfig, {_TITLE}), 'A') || "
    "setweight(to_tsvector('english'::regconfig, search_body), 'B')"
)

EVENT_KINDS = (
    "created",
    "field_changed",
    "deleted",
    "restored",
    "comment_added",
    "comment_edited",
    "comment_deleted",
    "attachment_added",
    "attachment_removed",
    "sprint_carried_over",
)


class Issue(Base):
    __tablename__ = "issues"
    __table_args__ = (
        UniqueConstraint("project_id", "id"),
        UniqueConstraint("project_id", "number"),
        UniqueConstraint("project_id", "rank", deferrable=True, initially="IMMEDIATE"),
        ForeignKeyConstraint(["project_id", "status_id"], ["statuses.project_id", "statuses.id"]),
        ForeignKeyConstraint(["project_id", "sprint_id"], ["sprints.project_id", "sprints.id"]),
        ForeignKeyConstraint(["project_id", "parent_id"], ["issues.project_id", "issues.id"]),
        ForeignKeyConstraint(
            ["project_id", "task_list_id"], ["task_lists.project_id", "task_lists.id"]
        ),
        ForeignKeyConstraint(
            ["project_id", "parent_task_id"],
            ["issues.project_id", "issues.id"],
            name="fk_issues_project_id_parent_task_id_issues",
        ),
        CheckConstraint(in_list("type", ISSUE_TYPES), name="type"),
        CheckConstraint("priority BETWEEN 1 AND 5", name="priority"),
        CheckConstraint("story_points IS NULL OR story_points BETWEEN 0 AND 999", name="points"),
        CheckConstraint("NOT (type = 'epic' AND parent_id IS NOT NULL)", name="epic_no_parent"),
        CheckConstraint("parent_task_id IS NULL OR parent_task_id <> id", name="not_own_parent"),
        CheckConstraint(
            "estimate_hours IS NULL OR estimate_hours BETWEEN 0 AND 9999", name="estimate"
        ),
        Index(None, "project_id", "status_id", "rank"),
        Index(None, "assignee_id", postgresql_where=text("deleted_at IS NULL")),
        Index(None, "due_date", postgresql_where=text("deleted_at IS NULL")),
        Index(None, "sprint_id"),
        Index(None, "parent_id"),
        Index(None, "task_list_id"),
        Index(None, "parent_task_id"),
        Index(None, "reporter_id"),
        # Home page and projects list (migration 0010, docs/scaling.md).
        Index(
            "ix_issues_live_project_status",
            "project_id",
            "status_id",
            postgresql_include=["id"],
            postgresql_where=text("deleted_at IS NULL"),
        ),
        Index(None, "created_at"),
        Index(None, "resolved_at", postgresql_where=text("resolved_at IS NOT NULL")),
        Index(None, "search_vector", postgresql_using="gin"),
        Index(
            "ix_issues_title_trgm",
            "title",
            postgresql_using="gin",
            postgresql_ops={"title": "gin_trgm_ops"},
        ),
        Index(
            "ix_issues_search_body_trgm",
            "search_body",
            postgresql_using="gin",
            postgresql_ops={"search_body": "gin_trgm_ops"},
        ),
    )

    id: Mapped[uuid.UUID] = uuid_pk()
    project_id: Mapped[uuid.UUID] = mapped_column(ForeignKey("projects.id"))
    number: Mapped[int] = mapped_column(Integer)
    type: Mapped[str] = mapped_column(Text, server_default=text("'task'"))
    template_key: Mapped[str | None] = mapped_column(Text)
    title: Mapped[str] = mapped_column(Text)
    description_md: Mapped[str] = mapped_column(Text, server_default=text("''"))
    # Description as indexed: unchanged template prompts removed, normalised (architecture.md 7).
    search_body: Mapped[str] = mapped_column(Text, server_default=text("''"))
    status_id: Mapped[uuid.UUID] = mapped_column()
    priority: Mapped[int] = mapped_column(SmallInteger, server_default=text("3"))
    assignee_id: Mapped[uuid.UUID | None] = mapped_column(ForeignKey("users.id"))
    reporter_id: Mapped[uuid.UUID] = mapped_column(ForeignKey("users.id"))
    due_date: Mapped[date | None] = mapped_column(Date)
    story_points: Mapped[int | None] = mapped_column(SmallInteger)
    parent_id: Mapped[uuid.UUID | None] = mapped_column()
    sprint_id: Mapped[uuid.UUID | None] = mapped_column()
    # Zoho-style hierarchy: a task sits in a task list (which may sit in a phase), and a
    # sub-task is a task under another task, one level deep. `parent_id` stays the epic link.
    task_list_id: Mapped[uuid.UUID | None] = mapped_column()
    parent_task_id: Mapped[uuid.UUID | None] = mapped_column()
    start_date: Mapped[date | None] = mapped_column(Date)
    estimate_hours: Mapped[Decimal | None] = mapped_column(Numeric(7, 2))
    # Values of the project's custom fields, as {field_id: value}.
    custom_fields: Mapped[dict[str, Any]] = mapped_column(JSONB, server_default=text("'{}'::jsonb"))
    # {"unit": "day"|"week"|"month", "interval": 1, "remaining": 3 or null}
    recurrence: Mapped[dict[str, Any] | None] = mapped_column(JSONB)
    rank: Mapped[str] = mapped_column(Text(collation="C"))
    search_vector: Mapped[Any] = mapped_column(
        TSVECTOR, Computed(SEARCH_VECTOR_SQL, persisted=True)
    )
    resolved_at: Mapped[datetime | None] = mapped_column(DateTime(timezone=True))
    deleted_at: Mapped[datetime | None] = mapped_column(DateTime(timezone=True))
    deleted_by: Mapped[uuid.UUID | None] = mapped_column(ForeignKey("users.id"))
    created_at: Mapped[datetime] = created_at_column()
    updated_at: Mapped[datetime] = updated_at_column()


class IssueLabel(Base):
    __tablename__ = "issue_labels"
    __table_args__ = (
        ForeignKeyConstraint(["project_id", "issue_id"], ["issues.project_id", "issues.id"]),
        ForeignKeyConstraint(
            ["project_id", "label_id"], ["labels.project_id", "labels.id"], ondelete="CASCADE"
        ),
        Index(None, "label_id"),
        Index(None, "project_id", "issue_id"),
        Index(None, "project_id", "label_id"),
    )

    project_id: Mapped[uuid.UUID] = mapped_column()
    issue_id: Mapped[uuid.UUID] = mapped_column(primary_key=True)
    label_id: Mapped[uuid.UUID] = mapped_column(primary_key=True)


class IssueEvent(Base):
    """Append-only issue history (the app role has only SELECT and INSERT)."""

    __tablename__ = "issue_events"
    __table_args__ = (
        CheckConstraint(in_list("kind", EVENT_KINDS), name="kind"),
        Index(None, "issue_id", "created_at"),
        Index("ix_issue_events_project_id_created_at", "project_id", text("created_at DESC")),
        Index(None, "actor_id"),
        Index(None, "created_at"),
        Index("ix_issue_events_repeat", "issue_id", postgresql_where=text("field = 'repeat'")),
    )

    id: Mapped[uuid.UUID] = uuid_pk()
    project_id: Mapped[uuid.UUID] = mapped_column(ForeignKey("projects.id"))
    issue_id: Mapped[uuid.UUID] = mapped_column(ForeignKey("issues.id"))
    actor_id: Mapped[uuid.UUID | None] = mapped_column(ForeignKey("users.id"))
    kind: Mapped[str] = mapped_column(Text)
    field: Mapped[str | None] = mapped_column(Text)
    old_value: Mapped[Any] = mapped_column(JSONB, nullable=True)
    new_value: Mapped[Any] = mapped_column(JSONB, nullable=True)
    schema_version: Mapped[int] = mapped_column(SmallInteger, server_default=text("1"))
    created_at: Mapped[datetime] = created_at_column()


class Comment(Base):
    __tablename__ = "comments"
    __table_args__ = (
        UniqueConstraint("issue_id", "id"),
        Index(None, "author_id"),
        Index(None, "issue_id", "created_at"),
    )

    id: Mapped[uuid.UUID] = uuid_pk()
    issue_id: Mapped[uuid.UUID] = mapped_column(ForeignKey("issues.id"))
    author_id: Mapped[uuid.UUID] = mapped_column(ForeignKey("users.id"))
    body_md: Mapped[str] = mapped_column(Text)
    edited_at: Mapped[datetime | None] = mapped_column(DateTime(timezone=True))
    deleted_at: Mapped[datetime | None] = mapped_column(DateTime(timezone=True))
    deleted_by: Mapped[uuid.UUID | None] = mapped_column(ForeignKey("users.id"))
    created_at: Mapped[datetime] = created_at_column()
    updated_at: Mapped[datetime] = updated_at_column()
    # An internal note: a ticket's requester never sees it (docs/ticketing.md).
    is_internal: Mapped[bool] = mapped_column(Boolean, server_default=text("false"))


class Attachment(Base):
    __tablename__ = "attachments"
    __table_args__ = (
        ForeignKeyConstraint(["project_id", "issue_id"], ["issues.project_id", "issues.id"]),
        ForeignKeyConstraint(["issue_id", "comment_id"], ["comments.issue_id", "comments.id"]),
        CheckConstraint(in_list("state", ("staged", "attached", "deleted")), name="state"),
        CheckConstraint("state = 'staged' OR issue_id IS NOT NULL", name="attached_has_issue"),
        Index(None, "project_id"),
        Index(None, "issue_id"),
        Index(None, "comment_id"),
        Index(None, "uploaded_by", "created_at"),
        Index(None, "created_at", postgresql_where=text("state = 'staged'")),
    )

    id: Mapped[uuid.UUID] = uuid_pk()
    project_id: Mapped[uuid.UUID] = mapped_column(ForeignKey("projects.id"))
    issue_id: Mapped[uuid.UUID | None] = mapped_column()
    comment_id: Mapped[uuid.UUID | None] = mapped_column()
    state: Mapped[str] = mapped_column(Text, server_default=text("'staged'"))
    uploaded_by: Mapped[uuid.UUID] = mapped_column(ForeignKey("users.id"))
    filename: Mapped[str] = mapped_column(Text)
    storage_key: Mapped[str] = mapped_column(Text)
    mime_type: Mapped[str] = mapped_column(Text)
    size_bytes: Mapped[int] = mapped_column(BigInteger)
    sha256: Mapped[str] = mapped_column(Text)
    deleted_at: Mapped[datetime | None] = mapped_column(DateTime(timezone=True))
    deleted_by: Mapped[uuid.UUID | None] = mapped_column(ForeignKey("users.id"))
    created_at: Mapped[datetime] = created_at_column()
