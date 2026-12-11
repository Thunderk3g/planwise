"""Support operations (docs/support-operations.md): clients, SLA targets per support level on
a desk, and the desk's escalation contacts."""

from __future__ import annotations

import uuid
from datetime import datetime

from sqlalchemy import Boolean, CheckConstraint, ForeignKey, Index, Integer, Text, text
from sqlalchemy.orm import Mapped, mapped_column

from app.models.base import Base, created_at_column, in_list, updated_at_column, uuid_pk

LEVELS = ("L1", "L2", "L3")


class Client(Base):
    """A company the team supports. Requesters, projects and tickets can belong to one."""

    __tablename__ = "clients"
    __table_args__ = (
        CheckConstraint("length(btrim(name)) BETWEEN 1 AND 120", name="name"),
        Index("uq_clients_lower_name", text("lower(name)"), unique=True),
    )

    id: Mapped[uuid.UUID] = uuid_pk()
    name: Mapped[str] = mapped_column(Text)
    is_active: Mapped[bool] = mapped_column(Boolean, server_default=text("true"))
    created_at: Mapped[datetime] = created_at_column()
    updated_at: Mapped[datetime] = updated_at_column()


class SupportLevel(Base):
    """SLA targets for one level on one desk. A missing row or a null target falls back to
    the request type's own hours."""

    __tablename__ = "support_levels"
    __table_args__ = (
        CheckConstraint(in_list("level", LEVELS), name="level"),
        CheckConstraint(
            "first_response_hours IS NULL OR first_response_hours BETWEEN 1 AND 8760",
            name="first_response",
        ),
        CheckConstraint(
            "resolution_hours IS NULL OR resolution_hours BETWEEN 1 AND 8760", name="resolution"
        ),
    )

    project_id: Mapped[uuid.UUID] = mapped_column(
        ForeignKey("projects.id", ondelete="CASCADE"), primary_key=True
    )
    level: Mapped[str] = mapped_column(Text, primary_key=True)
    first_response_hours: Mapped[int | None] = mapped_column(Integer)
    resolution_hours: Mapped[int | None] = mapped_column(Integer)
    updated_at: Mapped[datetime] = updated_at_column()


class EscalationContact(Base):
    """A senior person told when a ticket on this desk misses an SLA target."""

    __tablename__ = "escalation_contacts"

    project_id: Mapped[uuid.UUID] = mapped_column(
        ForeignKey("projects.id", ondelete="CASCADE"), primary_key=True
    )
    user_id: Mapped[uuid.UUID] = mapped_column(
        ForeignKey("users.id", ondelete="CASCADE"), primary_key=True, index=True
    )
    created_at: Mapped[datetime] = created_at_column()
