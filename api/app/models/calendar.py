"""Shared calendar entries (F-03): an event or a reminder on a project's calendar."""

from __future__ import annotations

import uuid
from datetime import date, datetime, time

from sqlalchemy import CheckConstraint, Date, DateTime, ForeignKey, Index, Text, Time, text
from sqlalchemy.orm import Mapped, mapped_column

from app.models.base import Base, created_at_column, in_list, updated_at_column, uuid_pk

CALENDAR_KINDS = ("event", "reminder")


class CalendarEvent(Base):
    """Seen by everyone who can see the project. `at_time` is in the Planwise time zone;
    none means all day. A reminder tells the project's members in the bell when it comes."""

    __tablename__ = "calendar_events"
    __table_args__ = (
        CheckConstraint(in_list("kind", CALENDAR_KINDS), name="kind"),
        CheckConstraint("length(title) BETWEEN 1 AND 200", name="title"),
        CheckConstraint("end_time IS NULL OR end_time > at_time", name="end_time"),
        Index(None, "project_id", "on_date"),
        Index(None, "remind_at"),
    )

    id: Mapped[uuid.UUID] = uuid_pk()
    project_id: Mapped[uuid.UUID] = mapped_column(ForeignKey("projects.id", ondelete="CASCADE"))
    kind: Mapped[str] = mapped_column(Text, server_default=text("'event'"))
    title: Mapped[str] = mapped_column(Text)
    on_date: Mapped[date] = mapped_column(Date)
    at_time: Mapped[time | None] = mapped_column(Time)
    end_time: Mapped[time | None] = mapped_column(Time)  # optional; only with at_time
    note: Mapped[str] = mapped_column(Text, server_default=text("''"))
    # When the bell reminder is due (UTC), and when it went out; none for plain events.
    remind_at: Mapped[datetime | None] = mapped_column(DateTime(timezone=True))
    reminded_at: Mapped[datetime | None] = mapped_column(DateTime(timezone=True))
    created_by: Mapped[uuid.UUID | None] = mapped_column(
        ForeignKey("users.id", ondelete="SET NULL")
    )
    created_at: Mapped[datetime] = created_at_column()
    updated_at: Mapped[datetime] = updated_at_column()
