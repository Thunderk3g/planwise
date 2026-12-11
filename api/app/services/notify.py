"""Notification rows (architecture.md 6.2). Only the worker's sweep sends email.

Recipients are filtered here and again when anything is shown or sent: a person must be
active and able to see the project (a member, or a global Admin) or, for a ticket, be its
requester. The person who made the change is never notified.
"""

from __future__ import annotations

import uuid
from collections.abc import Iterable
from typing import Any

from sqlalchemy import select, text
from sqlalchemy.dialects.postgresql import insert
from sqlalchemy.orm import Session

from app.config import Settings
from app.models import Notification, NotificationPref, ProjectMember, Ticket, User
from app.services.common import utcnow

KINDS = (
    "assigned",
    "mentioned",
    "commented",
    "status_changed",
    "due_soon",
    "admin_alert",
    "calendar_reminder",
    # Ticketing portal (docs/ticketing.md)
    "ticket_created",
    "ticket_reply",
    "ticket_status",
    "sla_breached",
)


def email_state(settings: Settings, kind: str, mode: str | None, mentions_now: bool | None) -> str:
    if not settings.smtp_configured:
        return "skipped"
    mode = mode or "immediate"
    if mode == "off":
        return "skipped"
    if mode == "daily":
        return "pending" if kind == "mentioned" and (mentions_now is not False) else "digest"
    return "pending"


def allowed_recipients(
    db: Session,
    project_id: uuid.UUID | None,
    user_ids: set[uuid.UUID],
    ticket_issue_id: uuid.UUID | None = None,
) -> dict[uuid.UUID, tuple[str | None, bool | None]]:
    """Active people who can see the project (or raised the ticket `ticket_issue_id`), with
    their email preferences."""
    if not user_ids:
        return {}
    rows = db.execute(
        select(
            User.id,
            User.is_admin,
            NotificationPref.email_mode,
            NotificationPref.mentions_immediately,
        )
        .outerjoin(NotificationPref, NotificationPref.user_id == User.id)
        .where(User.id.in_(user_ids), User.is_active.is_(True))
    ).all()
    members: set[uuid.UUID] = set()
    if project_id is not None:
        members = set(
            db.scalars(
                select(ProjectMember.user_id).where(
                    ProjectMember.project_id == project_id, ProjectMember.user_id.in_(user_ids)
                )
            )
        )
    requester = (
        db.scalar(select(Ticket.requester_id).where(Ticket.issue_id == ticket_issue_id))
        if ticket_issue_id is not None
        else None
    )
    return {
        row.id: (row.email_mode, row.mentions_immediately)
        for row in rows
        if project_id is None or row.is_admin or row.id in members or row.id == requester
    }


def notify(
    db: Session,
    settings: Settings,
    *,
    kind: str,
    recipients: Iterable[uuid.UUID | None],
    actor_id: uuid.UUID | None,
    project_id: uuid.UUID | None,
    issue_id: uuid.UUID | None,
    payload: dict[str, Any],
    dedupe_key: str | None = None,
    ticket_issue_id: uuid.UUID | None = None,
) -> int:
    """Create notifications. `ticket_issue_id`: also allow the requester of that ticket, who
    is usually not a project member."""
    assert kind in KINDS
    wanted = {r for r in recipients if r is not None and r != actor_id}
    allowed = allowed_recipients(db, project_id, wanted, ticket_issue_id)
    now = utcnow()
    created = 0
    for user_id, (mode, mentions_now) in allowed.items():
        state = email_state(settings, kind, mode, mentions_now)
        statement = insert(Notification).values(
            user_id=user_id,
            project_id=project_id,
            issue_id=issue_id,
            actor_id=actor_id,
            kind=kind,
            payload=payload,
            email_state=state,
            next_attempt_at=now if state in ("pending", "digest") else None,
            dedupe_key=f"{dedupe_key}:{user_id}" if dedupe_key else None,
        )
        if dedupe_key:
            statement = statement.on_conflict_do_nothing(
                index_elements=["dedupe_key"], index_where=text("dedupe_key IS NOT NULL")
            )
        created += len(db.execute(statement.returning(Notification.id)).all())
    return created
