"""The Planwise licence, fixed in the code: the period it may be used in and how many people.

Planwise works normally from LICENCE_START until the end of the day before LICENCE_END, in
Planwise's time zone. From LICENCE_END on it is read-only: everyone can still sign in, see
their work and export reports, but nothing can be created or changed (see READ_ONLY_ALLOWED
for the few actions that stay open so people can still get in). No data is removed.

At most MAX_USERS people can have an active staff account. Open staff invites count too, so
an admin cannot invite past the cap; deactivating someone frees their place. Help desk
requesters (portal-only accounts for the people who raise tickets) don't count.

Changing any of these needs a new release of Planwise.
"""

from __future__ import annotations

from datetime import date, tzinfo
from typing import Any

from sqlalchemy import func, select
from sqlalchemy.orm import Session

LICENCE_START = date(2026, 1, 1)
LICENCE_END = date(2027, 1, 1)  # the first day Planwise is read-only
MAX_USERS = 40
WARN_DAYS = 30

# Writes that stay open after the licence ends, so people can still sign in and out, set a
# new password, and mark notifications read. Paths are under /api/v1.
READ_ONLY_ALLOWED = (
    "/auth/login",
    "/auth/logout",
    "/auth/activity",
    "/auth/password",
    "/auth/password-reset/request",
    "/auth/password-reset/complete",
    "/auth/invites/inspect",
    "/notifications/",
)
READ_ONLY_ALLOWED_PATTERNS = ("/clear-lock", "/reset-link")  # admins helping people get in


def today(tz: tzinfo) -> date:
    """Today in Planwise's time zone. A function so that tests can move the clock."""
    from app.services.common import utcnow

    return utcnow().astimezone(tz).date()


def expired(tz: tzinfo) -> bool:
    return not (LICENCE_START <= today(tz) < LICENCE_END)


def write_allowed(path: str) -> bool:
    """May this write go through once the licence has ended? `path` is under /api/v1."""
    return path.startswith(READ_ONLY_ALLOWED) or path.endswith(READ_ONLY_ALLOWED_PATTERNS)


def active_users(db: Session) -> int:
    from app.models import User

    # Help desk requesters (portal-only accounts) don't take a place.
    return (
        db.scalar(
            select(func.count())
            .select_from(User)
            .where(User.is_active.is_(True), User.account_type == "staff")
        )
        or 0
    )


def open_invites(db: Session) -> int:
    from app.models import Invite
    from app.services.common import utcnow

    return (
        db.scalar(
            select(func.count())
            .select_from(Invite)
            .where(
                Invite.account_type == "staff",
                Invite.accepted_at.is_(None),
                Invite.revoked_at.is_(None),
                Invite.expires_at > utcnow(),
            )
        )
        or 0
    )


def state(db: Session, tz: tzinfo) -> dict[str, Any]:
    """What the app shows about the licence: dates, days left, and places used."""
    day = today(tz)
    days_left = (LICENCE_END - day).days
    users = active_users(db)
    invites = open_invites(db)
    return {
        "start": LICENCE_START,
        "end": LICENCE_END,
        "days_left": max(0, days_left),
        "expired": not (LICENCE_START <= day < LICENCE_END),
        "ending_soon": 0 < days_left <= WARN_DAYS,
        "max_users": MAX_USERS,
        "users": users,
        "open_invites": invites,
        "places_left": max(0, MAX_USERS - users - invites),
    }
