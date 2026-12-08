"""The bell: notifications a person can still see (architecture.md 6.2, M10).

Every read filters through visible_project_ids(recipient): someone removed from a project
or deactivated stops seeing notifications about it at once.
"""

from __future__ import annotations

import uuid
from datetime import datetime
from typing import Any

from sqlalchemy import Select, func, or_, select, update
from sqlalchemy.orm import Session

from app.authz import visible_project_ids
from app.core.errors import AppError
from app.core.session import Actor
from app.models import Notification
from app.services.common import field_error, utcnow

PAGE = 30


def describe(kind: str, payload: dict[str, Any]) -> str:
    """One plain sentence, used in the bell and in emails. Never description or comment text."""
    actor = payload.get("actor_name") or "Someone"
    key = payload.get("issue_key", "")
    title = payload.get("issue_title", "")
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
    return f"{actor} updated {key}: {title}"


def link_for(kind: str, payload: dict[str, Any]) -> str:
    if kind == "admin_alert":
        return "/admin/status"
    if kind == "calendar_reminder" and payload.get("project_key"):
        return f"/p/{payload['project_key']}/calendar"
    key = payload.get("issue_key")
    return f"/i/{key}" if key else "/"


def _visible(actor: Actor) -> Select[Any]:
    return select(Notification).where(
        Notification.user_id == actor.user_id,
        or_(
            Notification.project_id.is_(None),
            Notification.project_id.in_(visible_project_ids(actor)),
        ),
    )


def notification_out(item: Notification) -> dict[str, Any]:
    return {
        "id": item.id,
        "kind": item.kind,
        "text": describe(item.kind, item.payload),
        "link": link_for(item.kind, item.payload),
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
    return {"items": [notification_out(n) for n in page], "next_cursor": next_cursor}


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
    return notification_out(item)


def mark_all_read(db: Session, actor: Actor) -> int:
    result = db.execute(
        update(Notification)
        .where(Notification.user_id == actor.user_id, Notification.read_at.is_(None))
        .values(read_at=utcnow())
    )
    return result.rowcount or 0
