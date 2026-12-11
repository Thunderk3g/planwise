"""Meetings and AI (optional feature): outside-service settings, recorded meetings, their
transcript pieces, the tasks an AI proposes from them, and a record of every outside call."""

from __future__ import annotations

import uuid
from datetime import date, datetime
from typing import Any

from sqlalchemy import (
    BigInteger,
    CheckConstraint,
    Date,
    DateTime,
    ForeignKey,
    Index,
    Integer,
    LargeBinary,
    SmallInteger,
    Text,
    UniqueConstraint,
    text,
)
from sqlalchemy.dialects.postgresql import JSONB, UUID
from sqlalchemy.orm import Mapped, mapped_column

from app.models.base import Base, created_at_column, in_list, updated_at_column, uuid_pk

INTEGRATION_KINDS = ("speech", "ai", "meetings")
MEETING_STATUSES = ("uploading", "queued", "processing", "ready", "failed")
MEETING_SOURCES = ("recording", "upload")
PIECE_STATUSES = ("pending", "done", "failed")
PROPOSAL_STATUSES = ("proposed", "accepted", "dropped")
USAGE_KINDS = ("speech", "ai")


class IntegrationSetting(Base):
    """One row per outside service. The key is stored encrypted and never sent back."""

    __tablename__ = "integration_settings"
    __table_args__ = (CheckConstraint(in_list("kind", INTEGRATION_KINDS), name="kind"),)

    kind: Mapped[str] = mapped_column(Text, primary_key=True)
    provider: Mapped[str] = mapped_column(Text, server_default=text("''"))
    model: Mapped[str] = mapped_column(Text, server_default=text("''"))
    secret: Mapped[bytes | None] = mapped_column(LargeBinary)
    secret_hint: Mapped[str] = mapped_column(Text, server_default=text("''"))
    options: Mapped[dict[str, Any]] = mapped_column(JSONB, server_default=text("'{}'::jsonb"))
    updated_by: Mapped[uuid.UUID | None] = mapped_column(
        ForeignKey("users.id", ondelete="SET NULL"), index=True
    )
    updated_at: Mapped[datetime] = updated_at_column()


class Meeting(Base):
    __tablename__ = "meetings"
    __table_args__ = (
        UniqueConstraint("project_id", "id"),
        CheckConstraint(in_list("status", MEETING_STATUSES), name="status"),
        CheckConstraint(in_list("source", MEETING_SOURCES), name="source"),
        Index("ix_meetings_status", "status"),
    )

    id: Mapped[uuid.UUID] = uuid_pk()
    project_id: Mapped[uuid.UUID] = mapped_column(
        ForeignKey("projects.id", ondelete="CASCADE"), index=True
    )
    created_by: Mapped[uuid.UUID | None] = mapped_column(
        ForeignKey("users.id", ondelete="SET NULL"), index=True
    )
    title: Mapped[str] = mapped_column(Text)
    held_on: Mapped[date] = mapped_column(Date)
    language: Mapped[str] = mapped_column(Text, server_default=text("'unknown'"))
    minutes_language: Mapped[str] = mapped_column(Text, server_default=text("'en'"))
    source: Mapped[str] = mapped_column(Text)
    filename: Mapped[str] = mapped_column(Text, server_default=text("''"))
    status: Mapped[str] = mapped_column(Text, server_default=text("'uploading'"))
    stage: Mapped[str] = mapped_column(Text, server_default=text("''"))
    error_code: Mapped[str | None] = mapped_column(Text)
    error: Mapped[str | None] = mapped_column(Text)
    next_seq: Mapped[int] = mapped_column(Integer, server_default=text("0"))
    size_bytes: Mapped[int] = mapped_column(BigInteger, server_default=text("0"))
    duration_seconds: Mapped[int] = mapped_column(Integer, server_default=text("0"))
    pieces_total: Mapped[int] = mapped_column(Integer, server_default=text("0"))
    pieces_done: Mapped[int] = mapped_column(Integer, server_default=text("0"))
    consent_at: Mapped[datetime] = mapped_column(DateTime(timezone=True))
    summary: Mapped[str] = mapped_column(Text, server_default=text("''"))
    minutes_md: Mapped[str] = mapped_column(Text, server_default=text("''"))
    decisions: Mapped[list[Any]] = mapped_column(JSONB, server_default=text("'[]'::jsonb"))
    transcript: Mapped[str] = mapped_column(Text, server_default=text("''"))
    clean_parts: Mapped[list[Any]] = mapped_column(JSONB, server_default=text("'[]'::jsonb"))
    transcript_clean: Mapped[str] = mapped_column(Text, server_default=text("''"))
    attempts: Mapped[int] = mapped_column(Integer, server_default=text("0"))
    heartbeat_at: Mapped[datetime | None] = mapped_column(DateTime(timezone=True))
    # none -> parts (pieces as sent by the browser) -> master (one compact file) -> deleted
    audio_state: Mapped[str] = mapped_column(Text, server_default=text("'none'"))
    audio_delete_after: Mapped[datetime | None] = mapped_column(DateTime(timezone=True))
    usage: Mapped[dict[str, Any]] = mapped_column(JSONB, server_default=text("'{}'::jsonb"))
    processed_at: Mapped[datetime | None] = mapped_column(DateTime(timezone=True))
    created_at: Mapped[datetime] = created_at_column()
    updated_at: Mapped[datetime] = updated_at_column()


class MeetingPiece(Base):
    """One slice of audio under 30 seconds, and the text heard in it."""

    __tablename__ = "meeting_pieces"
    __table_args__ = (CheckConstraint(in_list("status", PIECE_STATUSES), name="status"),)

    meeting_id: Mapped[uuid.UUID] = mapped_column(
        ForeignKey("meetings.id", ondelete="CASCADE"), primary_key=True
    )
    seq: Mapped[int] = mapped_column(Integer, primary_key=True)
    start_seconds: Mapped[int] = mapped_column(Integer)
    status: Mapped[str] = mapped_column(Text, server_default=text("'pending'"))
    body: Mapped[str] = mapped_column(Text, server_default=text("''"))
    attempts: Mapped[int] = mapped_column(Integer, server_default=text("0"))


class MeetingProposal(Base):
    """A task the AI suggests. It becomes a real task only when a person accepts it."""

    __tablename__ = "meeting_proposals"
    __table_args__ = (
        CheckConstraint(in_list("status", PROPOSAL_STATUSES), name="status"),
        CheckConstraint("priority BETWEEN 1 AND 5", name="priority"),
    )

    id: Mapped[uuid.UUID] = uuid_pk()
    meeting_id: Mapped[uuid.UUID] = mapped_column(
        ForeignKey("meetings.id", ondelete="CASCADE"), index=True
    )
    position: Mapped[int] = mapped_column(Integer)
    title: Mapped[str] = mapped_column(Text)
    description: Mapped[str] = mapped_column(Text, server_default=text("''"))
    assignee_id: Mapped[uuid.UUID | None] = mapped_column(
        ForeignKey("users.id", ondelete="SET NULL"), index=True
    )
    assignee_spoken: Mapped[str] = mapped_column(Text, server_default=text("''"))
    due_date: Mapped[date | None] = mapped_column(Date)
    due_spoken: Mapped[str] = mapped_column(Text, server_default=text("''"))
    task_list_id: Mapped[uuid.UUID | None] = mapped_column(
        ForeignKey("task_lists.id", ondelete="SET NULL"), index=True
    )
    priority: Mapped[int] = mapped_column(SmallInteger, server_default=text("3"))
    quote: Mapped[str] = mapped_column(Text, server_default=text("''"))
    status: Mapped[str] = mapped_column(Text, server_default=text("'proposed'"))
    issue_id: Mapped[uuid.UUID | None] = mapped_column(
        ForeignKey("issues.id", ondelete="SET NULL"), index=True
    )
    decided_by: Mapped[uuid.UUID | None] = mapped_column(
        ForeignKey("users.id", ondelete="SET NULL"), index=True
    )
    decided_at: Mapped[datetime | None] = mapped_column(DateTime(timezone=True))


class AiUsage(Base):
    """One row per call to an outside service: what was sent where, and how much."""

    __tablename__ = "ai_usage"
    __table_args__ = (
        CheckConstraint(in_list("kind", USAGE_KINDS), name="kind"),
        Index(None, "created_at"),
    )

    id: Mapped[uuid.UUID] = uuid_pk()
    kind: Mapped[str] = mapped_column(Text)
    purpose: Mapped[str] = mapped_column(Text)
    user_id: Mapped[uuid.UUID | None] = mapped_column(
        ForeignKey("users.id", ondelete="SET NULL"), index=True
    )
    meeting_id: Mapped[uuid.UUID | None] = mapped_column(UUID(as_uuid=True))
    provider: Mapped[str] = mapped_column(Text)
    model: Mapped[str] = mapped_column(Text)
    audio_seconds: Mapped[int] = mapped_column(Integer, server_default=text("0"))
    input_tokens: Mapped[int] = mapped_column(Integer, server_default=text("0"))
    output_tokens: Mapped[int] = mapped_column(Integer, server_default=text("0"))
    created_at: Mapped[datetime] = created_at_column()
