"""Service desk tickets (docs/ticketing.md): request types and one row per ticket.

A ticket is an ordinary issue in the service desk project plus a `tickets` row that holds the
requester, request type, SLA due times, who it is waiting on and the satisfaction rating.
"""

from __future__ import annotations

import uuid
from datetime import datetime

from sqlalchemy import (
    Boolean,
    CheckConstraint,
    DateTime,
    ForeignKey,
    ForeignKeyConstraint,
    Index,
    Integer,
    SmallInteger,
    Text,
    UniqueConstraint,
    text,
)
from sqlalchemy.dialects.postgresql import UUID
from sqlalchemy.orm import Mapped, mapped_column

from app.models.base import Base, created_at_column, in_list, updated_at_column, uuid_pk
from app.models.support import LEVELS

WAITING_ON = ("agent", "requester")


class RequestType(Base):
    """The kind of request a desk accepts, with its default priority, assignee and SLA."""

    __tablename__ = "request_types"
    __table_args__ = (
        UniqueConstraint("project_id", "id"),
        CheckConstraint("default_priority BETWEEN 1 AND 5", name="priority"),
        CheckConstraint(
            "first_response_hours IS NULL OR first_response_hours BETWEEN 1 AND 8760",
            name="first_response",
        ),
        CheckConstraint(
            "resolution_hours IS NULL OR resolution_hours BETWEEN 1 AND 8760", name="resolution"
        ),
        CheckConstraint(in_list("default_level", LEVELS), name="default_level"),
        Index(
            "uq_request_types_project_id_lower_name", "project_id", text("lower(name)"), unique=True
        ),
    )

    id: Mapped[uuid.UUID] = uuid_pk()
    project_id: Mapped[uuid.UUID] = mapped_column(ForeignKey("projects.id"))
    name: Mapped[str] = mapped_column(Text)
    description: Mapped[str] = mapped_column(Text, server_default=text("''"))
    form_hint: Mapped[str] = mapped_column(Text, server_default=text("''"))
    default_priority: Mapped[int] = mapped_column(SmallInteger, server_default=text("3"))
    first_response_hours: Mapped[int | None] = mapped_column(Integer)
    resolution_hours: Mapped[int | None] = mapped_column(Integer)
    default_assignee_id: Mapped[uuid.UUID | None] = mapped_column(
        ForeignKey("users.id", ondelete="SET NULL")
    )
    position: Mapped[int] = mapped_column(Integer, server_default=text("0"))
    is_active: Mapped[bool] = mapped_column(Boolean, server_default=text("true"))
    created_at: Mapped[datetime] = created_at_column()
    updated_at: Mapped[datetime] = updated_at_column()
    # The support level a new ticket of this type starts at (docs/support-operations.md).
    default_level: Mapped[str] = mapped_column(Text, server_default=text("'L1'"))


class Ticket(Base):
    """One row per ticket, next to its issue (the primary key is the issue's id)."""

    __tablename__ = "tickets"
    __table_args__ = (
        ForeignKeyConstraint(["project_id", "issue_id"], ["issues.project_id", "issues.id"]),
        # Only request_type_id is cleared (the ticket keeps its project). Request types are
        # deactivated rather than deleted, so this is a safety net.
        ForeignKeyConstraint(
            ["project_id", "request_type_id"],
            ["request_types.project_id", "request_types.id"],
            ondelete="SET NULL (request_type_id)",
        ),
        CheckConstraint(in_list("waiting_on", WAITING_ON), name="waiting_on"),
        CheckConstraint(
            "satisfaction IS NULL OR satisfaction BETWEEN 1 AND 5", name="satisfaction"
        ),
        CheckConstraint(in_list("level", LEVELS), name="level"),
    )

    issue_id: Mapped[uuid.UUID] = mapped_column(UUID(as_uuid=True), primary_key=True)
    project_id: Mapped[uuid.UUID] = mapped_column(UUID(as_uuid=True), index=True)
    request_type_id: Mapped[uuid.UUID | None] = mapped_column(UUID(as_uuid=True), index=True)
    requester_id: Mapped[uuid.UUID] = mapped_column(ForeignKey("users.id"), index=True)
    first_response_due_at: Mapped[datetime | None] = mapped_column(DateTime(timezone=True))
    resolution_due_at: Mapped[datetime | None] = mapped_column(DateTime(timezone=True))
    first_responded_at: Mapped[datetime | None] = mapped_column(DateTime(timezone=True))
    waiting_on: Mapped[str] = mapped_column(Text, server_default=text("'agent'"))
    last_public_activity_at: Mapped[datetime] = created_at_column()
    satisfaction: Mapped[int | None] = mapped_column(SmallInteger)
    satisfaction_comment: Mapped[str] = mapped_column(Text, server_default=text("''"))
    rated_at: Mapped[datetime | None] = mapped_column(DateTime(timezone=True))
    created_at: Mapped[datetime] = created_at_column()
    updated_at: Mapped[datetime] = updated_at_column()
    client_id: Mapped[uuid.UUID | None] = mapped_column(
        ForeignKey("clients.id", ondelete="SET NULL"), index=True
    )
    level: Mapped[str] = mapped_column(Text, server_default=text("'L1'"))
