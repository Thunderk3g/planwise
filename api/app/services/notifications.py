"""The bell: notifications a person can still see (architecture.md 6.2, M10).

Every read filters through visible_project_ids(recipient): someone removed from a project
or deactivated stops seeing notifications about it at once. Ticket notifications stay
visible to the ticket's requester, who is usually not a project member.
"""

from __future__ import annotations

import uuid
from datetime import datetime
from typing import Any

from sqlalchemy import Select, func, or_, select, update
from sqlalchemy.orm import Session

from app.authz import requested_issue_ids, visible_project_ids
from app.core.errors import AppError
from app.core.session import Actor
from app.models import Notification
from app.services.common import field_error, utcnow

PAGE = 30
# Kinds that always go to the person who raised a ticket.
REQUESTER_KINDS = frozenset({"ticket_reply", "ticket_status"})


def describe(kind: str, payload: dict[str, Any]) -> str:
    """One plain sentence, used in the bell and in emails. Never description or comment text."""
    actor = payload.get("actor_name") or "Someone"
    key = payload.get("issue_key", "")
    title = payload.get("issue_title")
    if title is None:
        title = payload.get("title", "")
    if kind == "assigned":
        return f"{actor} assigned you {key}: {title}"
    if kind == "mentioned":
        return f"{actor} mentioned you on {key}: {title}"
    if kind == "commented":
        return f"{actor} commented on {key}: {title}"
    if kind == "status_changed":
        return f"{actor} moved {key} to {payload.get('status', 'a new status')}: {title}"
    if kind == "due_soon":
        return f"{key} is due {payload.get('due_label', 'soon')}: {title}"
    if kind == "calendar_reminder":
        where = payload.get("project_name", "your project")
        return f"Reminder: {payload.get('title', '')} ({payload.get('when', 'today')}) in {where}"
    if kind == "admin_alert":
        check = payload.get("title", "a check")
        return f"Status page: {check} needs attention. {payload.get('summary', '')}".strip()
    if kind == "ticket_created":
        requester = payload.get("requester_name") or "Someone"
        request_type = payload.get("request_type")
        if request_type:
            return f"{requester} raised {key} ({request_type}): {title}"
        return f"{requester} raised {key}: {title}"
    if kind == "ticket_reply":
        author = payload.get("author_name") or "The service desk"
        return f"{author} replied to your request {key}: {title}"
    if kind == "ticket_status":
        return f"Your request {key} is now {payload.get('status', 'updated')}: {title}"
    if kind == "sla_breached":
        target = "first response" if payload.get("target") == "first_response" else "resolution"
        level = payload.get("level")
        if level:
            return f"{key} ({level}) missed its {target} target: {title}"
        return f"{key} missed its {target} target: {title}"
    return f"{actor} updated {key}: {title}"


def link_for(kind: str, payload: dict[str, Any], recipient_is_requester: bool = False) -> str:
    """Where the notification leads. Requesters follow their tickets in the portal, so a
    ticket notification to them (or any notification to a requester account) opens
    /portal/t/{key}."""
    if kind == "admin_alert":
        return "/admin/status"
    if kind == "calendar_reminder" and payload.get("project_key"):
        return f"/p/{payload['project_key']}/calendar"
    key = payload.get("issue_key")
    if not key:
        return "/portal" if recipient_is_requester else "/"
    if kind in REQUESTER_KINDS or recipient_is_requester:
        return f"/portal/t/{key}"
    return f"/i/{key}"


def _visible(actor: Actor) -> Select[Any]:
    return select(Notification).where(
        Notification.user_id == actor.user_id,
        or_(
            Notification.project_id.is_(None),
            Notification.project_id.in_(visible_project_ids(actor)),
            Notification.issue_id.in_(requested_issue_ids(actor.user_id)),
        ),
    )


def notification_out(item: Notification, recipient_is_requester: bool = False) -> dict[str, Any]:
    return {
        "id": item.id,
        "kind": item.kind,
        "text": describe(item.kind, item.payload),
        "link": link_for(item.kind, item.payload, recipient_is_requester),
        "issue_key": item.payload.get("issue_key"),
        "created_at": item.created_at,
        "read_at": item.read_at,
    }


def list_notifications(
    db: Session, actor: Actor, *, unread_only: bool, before: str | None, limit: int = PAGE
) -> dict[str, Any]:
    query = _visible(actor)
    if unread_only:
        query = query.where(Notification.read_at.is_(None))
    if before:
        try:
            moment_text, id_text = before.split("_", 1)
            moment, last_id = datetime.fromisoformat(moment_text), uuid.UUID(id_text)
        except ValueError as exc:
            raise field_error("before", "This list changed. Reload the page.") from exc
        query = query.where(
            or_(
                Notification.created_at < moment,
                (Notification.created_at == moment) & (Notification.id < last_id),
            )
        )
    rows = db.scalars(
        query.order_by(Notification.created_at.desc(), Notification.id.desc()).limit(limit + 1)
    ).all()
    page = rows[:limit]
    next_cursor = (
        f"{page[-1].created_at.isoformat()}_{page[-1].id}" if len(rows) > limit and page else None
    )
    return {
        "items": [notification_out(n, actor.is_requester) for n in page],
        "next_cursor": next_cursor,
    }


def unread_count(db: Session, actor: Actor) -> int:
    visible = _visible(actor).where(Notification.read_at.is_(None)).subquery()
    return int(db.scalar(select(func.count()).select_from(visible)) or 0)


def mark_read(db: Session, actor: Actor, notification_id: uuid.UUID) -> dict[str, Any]:
    item = db.scalar(_visible(actor).where(Notification.id == notification_id))
    if item is None:
        raise AppError("not_found", message="We can't find that notification.")
    if item.read_at is None:
        item.read_at = utcnow()
    db.flush()
    return notification_out(item, actor.is_requester)


def mark_all_read(db: Session, actor: Actor) -> int:
    result = db.execute(
        update(Notification)
        .where(Notification.user_id == actor.user_id, Notification.read_at.is_(None))
        .values(read_at=utcnow())
    )
    return result.rowcount or 0
