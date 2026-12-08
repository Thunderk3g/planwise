"""Shared calendar entries (F-03): events and reminders on a project's calendar.

Only the project's members see them (a global admin who is not a member does not).
Members add them; the person who added one, or a project admin, can change or delete it.
An entry has a date and, optionally, a start and an end time. A reminder puts a note in
the bell (and email, by each person's settings) of every project member when its time
comes; one with no time goes out at REMINDER_DEFAULT_TIME on its day. Entries do not repeat.
"""

from __future__ import annotations

import uuid
from datetime import date, datetime, time, timedelta, tzinfo
from typing import Any

from sqlalchemy import select
from sqlalchemy.orm import Session

from app.authz import Ctx
from app.config import Settings
from app.core.errors import AppError
from app.core.session import Actor
from app.core.text import clean, clean_line
from app.models import CalendarEvent, Project, ProjectMember, User
from app.services.common import field_error, utcnow
from app.services.notify import notify

REMINDER_DEFAULT_TIME = time(9, 0)
MAX_NOTE = 2000
# A reminder whose time passed more than this long ago (the worker was down) is not sent late.
LATE_LIMIT = timedelta(hours=12)


def when_label(on_date: date, at_time: time | None, end_time: time | None = None) -> str:
    day = f"{on_date:%a} {on_date.day} {on_date:%b}"
    if at_time is None:
        return f"{day}, all day"
    return f"{day}, {at_time:%H:%M}" + (f"\u2013{end_time:%H:%M}" if end_time else "")


def _remind_at(kind: str, on_date: date, at_time: time | None, tz: tzinfo) -> datetime | None:
    if kind != "reminder":
        return None
    return datetime.combine(on_date, at_time or REMINDER_DEFAULT_TIME, tz)


def event_out(
    event: CalendarEvent, project: Project, author: User | None, can_edit: bool
) -> dict[str, Any]:
    return {
        "id": event.id,
        "kind": event.kind,
        "title": event.title,
        "on_date": event.on_date,
        "at_time": event.at_time.strftime("%H:%M") if event.at_time else None,
        "end_time": event.end_time.strftime("%H:%M") if event.end_time else None,
        "note": event.note,
        "remind_at": event.remind_at,
        "reminded": event.reminded_at is not None,
        "project": {"key": project.key, "name": project.name},
        "created_by": {"id": author.id, "display_name": author.display_name} if author else None,
        "can_edit": can_edit,
        "created_at": event.created_at,
    }


def list_events(
    db: Session, actor: Actor, start: date, end: date, project_key: str | None
) -> list[dict[str, Any]]:
    if end < start or (end - start).days > 62:
        raise field_error("to", "Show at most two months at a time.")
    query = (
        select(CalendarEvent, Project, User)
        .join(Project, Project.id == CalendarEvent.project_id)
        .outerjoin(User, User.id == CalendarEvent.created_by)
        .where(
            CalendarEvent.project_id.in_(
                select(ProjectMember.project_id).where(ProjectMember.user_id == actor.user_id)
            ),
            CalendarEvent.on_date >= start,
            CalendarEvent.on_date <= end,
        )
        .order_by(CalendarEvent.on_date, CalendarEvent.at_time.nulls_first(), CalendarEvent.title)
        .limit(500)
    )
    if project_key:
        query = query.where(Project.key == project_key.upper())
    else:  # the calendar across projects leaves out archived ones, as it does for tasks
        query = query.where(Project.is_archived.is_(False))
    rows = db.execute(query).all()
    admin_of: set[uuid.UUID] = set()
    if not actor.is_admin:
        admin_of = set(
            db.scalars(
                select(ProjectMember.project_id).where(
                    ProjectMember.user_id == actor.user_id, ProjectMember.role == "admin"
                )
            )
        )
    member_of = set(
        db.scalars(
            select(ProjectMember.project_id).where(
                ProjectMember.user_id == actor.user_id, ProjectMember.role != "viewer"
            )
        )
    )

    def can_edit(event: CalendarEvent, project: Project) -> bool:
        if project.is_archived:
            return False
        if actor.is_admin or project.id in admin_of:
            return True
        return event.created_by == actor.user_id and project.id in member_of

    return [event_out(e, p, u, can_edit(e, p)) for e, p, u in rows]


def _clean_fields(fields: dict[str, Any]) -> dict[str, Any]:
    out = dict(fields)
    if "title" in out:
        out["title"] = clean_line(out["title"] or "")
        if not out["title"]:
            raise field_error("title", "Give it a title.")
        if len(out["title"]) > 200:
            raise field_error("title", "The title is too long (200 characters at most).")
    if "note" in out:
        out["note"] = clean(out["note"] or "").strip()
        if len(out["note"]) > MAX_NOTE:
            raise field_error("note", f"The note is too long ({MAX_NOTE} characters at most).")
    return out


def _check_times(event: CalendarEvent) -> None:
    if event.at_time is None:
        event.end_time = None  # all day
    elif event.end_time is not None and event.end_time <= event.at_time:
        raise field_error("end_time", "The end time must be after the start time.")


def _apply_reminder(event: CalendarEvent, tz: tzinfo) -> None:
    event.remind_at = _remind_at(event.kind, event.on_date, event.at_time, tz)
    # A time already past is not reminded about; a new time in the future is.
    now = utcnow()
    event.reminded_at = now if event.remind_at is not None and event.remind_at <= now else None


def _out(ctx: Ctx, event: CalendarEvent) -> dict[str, Any]:
    assert ctx.project is not None
    author = ctx.db.get(User, event.created_by) if event.created_by else None
    return event_out(event, ctx.project, author, True)


def create_event(ctx: Ctx, fields: dict[str, Any]) -> dict[str, Any]:
    assert ctx.project is not None
    fields = _clean_fields(fields)
    event = CalendarEvent(
        project_id=ctx.project.id,
        kind=fields["kind"],
        title=fields["title"],
        on_date=fields["on_date"],
        at_time=fields.get("at_time"),
        end_time=fields.get("end_time"),
        note=fields.get("note", ""),
        created_by=ctx.actor.user_id,
    )
    _check_times(event)
    _apply_reminder(event, ctx.settings.tz)
    ctx.db.add(event)
    ctx.db.commit()
    return _out(ctx, event)


def _editable(ctx: Ctx) -> CalendarEvent:
    event: CalendarEvent = ctx.resource
    if event.created_by != ctx.actor.user_id and not ctx.is_project_admin:
        raise AppError(
            "forbidden",
            message="Only the person who added this, or a project admin, can change it.",
        )
    return event


def update_event(ctx: Ctx, fields: dict[str, Any]) -> dict[str, Any]:
    event = _editable(ctx)
    fields = _clean_fields(fields)
    timing = {"kind", "on_date", "at_time"} & fields.keys()
    for name, value in fields.items():
        setattr(event, name, value)
    _check_times(event)
    if timing:
        _apply_reminder(event, ctx.settings.tz)
    ctx.db.commit()
    return _out(ctx, event)


def delete_event(ctx: Ctx) -> None:
    ctx.db.delete(_editable(ctx))
    ctx.db.commit()


def send_reminders(session: Session, settings: Settings) -> dict[str, Any]:
    """Worker: reminders whose time has come, to every member of their project, once each."""
    now = utcnow()
    due = session.execute(
        select(CalendarEvent, Project)
        .join(Project, Project.id == CalendarEvent.project_id)
        .where(
            CalendarEvent.remind_at <= now,
            CalendarEvent.remind_at > now - LATE_LIMIT,
            CalendarEvent.reminded_at.is_(None),
            Project.is_archived.is_(False),
        )
        .with_for_update(of=CalendarEvent, skip_locked=True)
    ).all()
    sent = 0
    for event, project in due:
        members = session.scalars(
            select(ProjectMember.user_id).where(ProjectMember.project_id == project.id)
        ).all()
        sent += notify(
            session,
            settings,
            kind="calendar_reminder",
            recipients=members,
            actor_id=None,
            project_id=project.id,
            issue_id=None,
            payload={
                "project_key": project.key,
                "project_name": project.name,
                "title": event.title,
                "when": when_label(event.on_date, event.at_time, event.end_time),
                "on_date": event.on_date.isoformat(),
            },
            dedupe_key=f"calendar:{event.id}:{event.remind_at:%Y%m%dT%H%M}",
        )
        event.reminded_at = now
    session.commit()
    return {"reminders": len(due), "notifications": sent}
