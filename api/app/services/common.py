"""Small helpers shared by services."""

from __future__ import annotations

import re
import uuid
from datetime import UTC, date, datetime, time, tzinfo
from typing import Annotated, Any

from pydantic import AfterValidator
from sqlalchemy import func, select
from sqlalchemy.orm import Session

from app.core.errors import AppError
from app.models import AuditEvent, TimeLog, User

EMAIL_RE = re.compile(r"^[^@\s]{1,64}@[^@\s]+\.[^@\s]{2,}$")
# The furthest `offset` a paged list takes. No real list is this long, and a number too
# large for the database's offset made the query fail (an internal error, not a 422).
MAX_OFFSET = 1_000_000


def _clock_time(value: time) -> time:
    return value.replace(tzinfo=None)


# A time of day in a request body, as read off a clock. "09:15Z", "09:15+05:45" and a number
# of seconds since midnight are read as a time with a zone; the zone is dropped and the clock
# time kept, as the database column does. Comparing a time that has a zone with one that has
# none raised an internal error.
TimeOfDay = Annotated[time, AfterValidator(_clock_time)]


def utcnow() -> datetime:
    return datetime.now(UTC)


def local_today(tz: tzinfo) -> date:
    """Today's date in the Planwise time zone (settings.tz), not the container's."""
    return utcnow().astimezone(tz).date()


def field_error(field: str, problem: str) -> AppError:
    return AppError(
        "validation_failed",
        message=problem,
        details={"fields": [{"field": field, "problem": problem}]},
    )


def invalid_input(field: str, problem: str) -> AppError:
    """A value of the wrong kind, worded and shaped like the request reader's own answer."""
    return AppError("validation_failed", details={"fields": [{"field": field, "problem": problem}]})


def check_email(email: str) -> str:
    email = email.strip()
    if not EMAIL_RE.match(email) or len(email) > 254:
        raise field_error("email", "Enter an email address like name@example.com.")
    return email


def find_user_by_email(db: Session, email: str) -> User | None:
    return db.scalar(select(User).where(func.lower(User.email) == email.strip().lower()))


def user_brief(user: User | None) -> dict[str, Any] | None:
    if user is None:
        return None
    return {"id": user.id, "display_name": user.display_name, "is_active": user.is_active}


def users_by_id(db: Session, ids: set[uuid.UUID | None]) -> dict[uuid.UUID, User]:
    wanted = {i for i in ids if i is not None}
    if not wanted:
        return {}
    return {u.id: u for u in db.scalars(select(User).where(User.id.in_(wanted)))}


def audit(
    db: Session,
    actor_id: uuid.UUID | None,
    action: str,
    *,
    target_type: str | None = None,
    target_id: uuid.UUID | None = None,
    ip: str | None = None,
    details: dict[str, Any] | None = None,
) -> None:
    db.add(
        AuditEvent(
            actor_id=actor_id,
            action=action,
            target_type=target_type,
            target_id=target_id,
            ip=ip,
            details=details or {},
        )
    )


def counted_time() -> Any:
    """Time that counts as logged: everything except entries an admin rejected (B-02).
    Rejected entries stay listed, greyed out, as a record."""
    return TimeLog.approval != "rejected"
