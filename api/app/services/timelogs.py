"""Time logs, the weekly timesheet and timesheet approval.

People log their own hours against a task. A project admin approves or rejects them; an
approved log can no longer be changed by its author.
"""

from __future__ import annotations

import uuid
from datetime import date, datetime, time, timedelta
from decimal import Decimal
from typing import Any

from sqlalchemy import and_, func, select
from sqlalchemy.orm import Session

from app.authz import Ctx, visible_project_ids
from app.core.errors import AppError
from app.core.session import Actor
from app.core.text import clean_line
from app.models import Issue, Project, ProjectMember, Status, TimeLog, User
from app.services.common import counted_time, field_error, user_brief, users_by_id, utcnow
from app.services.issues import IssueFilters, filtered, issue_key, require_live

MAX_NOTE = 500


def _hours(value: Any) -> Decimal:
    try:
        hours = Decimal(str(value)).quantize(Decimal("0.01"))
    except (ArithmeticError, ValueError) as exc:
        raise field_error("hours", "Enter the hours as a number, like 1.5.") from exc
    # Hours are kept to two decimal places: anything from 0.01 to 24 is taken (ten minutes
    # worked out from a start and an end time is 0.17). The forms step in quarters of an
    # hour, which is a help for typing and not a rule.
    if hours <= 0 or hours > 24:
        raise field_error("hours", "Enter between 0.01 and 24 hours.")
    return hours


def _day(value: date | None, today: date) -> date:
    if value is None:
        return today
    if value > today + timedelta(days=1):
        raise field_error("log_date", "Time can't be logged for a day that hasn't happened yet.")
    return value


def _span_hours(start: time, end: time) -> Decimal:
    minutes = (datetime.combine(date.min, end) - datetime.combine(date.min, start)).seconds // 60
    return (Decimal(minutes) / 60).quantize(Decimal("0.01"))


def _apply_times(log: TimeLog, data: dict[str, Any], hours_given: bool) -> None:
    """Set the optional start and end time of the work. With both, the hours are the time
    between them unless the hours were given too (a break taken in between, say)."""
    if "start_time" in data:
        log.start_time = data["start_time"]
    if "end_time" in data:
        log.end_time = data["end_time"]
    if log.end_time is not None and log.start_time is None:
        raise field_error("start_time", "Give the start time too, or leave the end time empty.")
    if log.start_time is not None and log.end_time is not None:
        if log.end_time <= log.start_time:
            raise field_error("end_time", "The end time must be after the start time.")
        span = _span_hours(log.start_time, log.end_time)
        if not hours_given:
            log.hours = span
        elif log.hours > span:
            raise field_error(
                "hours", f"That is more than the {span:g} h between the start and end time."
            )


def work_time(log: TimeLog) -> str:
    """The time of day of the work: start and end joined by a dash, "from 10:00", or ""."""
    if log.start_time is None:
        return ""
    if log.end_time is None:
        return f"from {log.start_time:%H:%M}"
    return f"{log.start_time:%H:%M}\u2013{log.end_time:%H:%M}"


def log_out(log: TimeLog, user: User | None = None, **extra: Any) -> dict[str, Any]:
    return {
        "id": log.id,
        "issue_id": log.issue_id,
        "user": user_brief(user) if user is not None else {"id": log.user_id},
        "log_date": log.log_date,
        "start_time": log.start_time.strftime("%H:%M") if log.start_time else None,
        "end_time": log.end_time.strftime("%H:%M") if log.end_time else None,
        "hours": float(log.hours),
        "is_billable": log.is_billable,
        "note": log.note,
        "approval": log.approval,
        "decided_at": log.decided_at,
        "created_at": log.created_at,
        **extra,
    }


def list_for_issue(db: Session, issue: Issue) -> dict[str, Any]:
    logs = db.scalars(
        select(TimeLog)
        .where(TimeLog.issue_id == issue.id)
        .order_by(TimeLog.log_date.desc(), TimeLog.created_at.desc())
    ).all()
    users = users_by_id(db, {log.user_id for log in logs})
    counted = [log for log in logs if log.approval != "rejected"]
    return {
        "items": [log_out(log, users.get(log.user_id)) for log in logs],
        "total_hours": float(sum((log.hours for log in counted), Decimal(0))),
        "billable_hours": float(sum((log.hours for log in counted if log.is_billable), Decimal(0))),
        "rejected_hours": float(
            sum((log.hours for log in logs if log.approval == "rejected"), Decimal(0))
        ),
    }


def add_log(ctx: Ctx, data: dict[str, Any]) -> dict[str, Any]:
    assert ctx.project is not None
    issue: Issue = ctx.resource
    require_live(issue)
    today = utcnow().astimezone(ctx.settings.tz).date()
    hours_given = data.get("hours") is not None
    if not hours_given and not (data.get("start_time") and data.get("end_time")):
        raise field_error("hours", "Enter the hours, or a start and an end time.")
    log = TimeLog(
        project_id=ctx.project.id,
        issue_id=issue.id,
        user_id=ctx.actor.user_id,
        log_date=_day(data.get("log_date"), today),
        hours=_hours(data["hours"]) if hours_given else Decimal(0),
        is_billable=bool(data.get("is_billable", True)),
        note=clean_line(data.get("note") or "")[:MAX_NOTE],
    )
    _apply_times(log, data, hours_given)
    if log.hours <= 0:
        raise field_error("end_time", "The end time must be after the start time.")
    ctx.db.add(log)
    ctx.db.flush()
    return log_out(log, ctx.db.get(User, ctx.actor.user_id))


def _own_open(ctx: Ctx) -> TimeLog:
    """Authors change their own logs until they are approved; project admins may change any."""
    log: TimeLog = ctx.resource
    if log.user_id != ctx.actor.user_id and not ctx.is_project_admin:
        raise ctx.deny(403, "not_own_time_log")
    if log.approval == "approved" and not ctx.is_project_admin:
        raise AppError("conflict", message="This time is approved, so it can't be changed.")
    return log


def update_log(ctx: Ctx, data: dict[str, Any]) -> dict[str, Any]:
    log = _own_open(ctx)
    today = utcnow().astimezone(ctx.settings.tz).date()
    if "hours" in data and data["hours"] is not None:
        log.hours = _hours(data["hours"])
    if "log_date" in data and data["log_date"] is not None:
        log.log_date = _day(data["log_date"], today)
    if "is_billable" in data and data["is_billable"] is not None:
        log.is_billable = bool(data["is_billable"])
    hours_given = data.get("hours") is not None
    if "start_time" in data or "end_time" in data or (hours_given and log.start_time):
        _apply_times(log, data, hours_given)
    if log.hours <= 0:  # a start and an end less than a minute apart come to no time at all
        raise field_error("end_time", "The end time must be after the start time.")
    if "note" in data:
        log.note = clean_line(data["note"] or "")[:MAX_NOTE]
    if log.approval == "rejected":
        log.approval, log.decided_by, log.decided_at = "pending", None, None
    log.updated_at = utcnow()
    ctx.db.flush()
    return log_out(log, ctx.db.get(User, log.user_id))


def delete_log(ctx: Ctx) -> None:
    ctx.db.delete(_own_open(ctx))
    ctx.db.flush()


def set_day(ctx: Ctx, log_date: date, hours: Any) -> dict[str, Any]:
    """One timesheet cell: the person's total for a task on a day. Zero clears the cell."""
    assert ctx.project is not None
    issue: Issue = ctx.resource
    require_live(issue)
    today = utcnow().astimezone(ctx.settings.tz).date()
    day = _day(log_date, today)
    existing = ctx.db.scalars(
        select(TimeLog).where(
            TimeLog.issue_id == issue.id,
            TimeLog.user_id == ctx.actor.user_id,
            TimeLog.log_date == day,
        )
    ).all()
    if any(log.approval == "approved" for log in existing):
        raise AppError("conflict", message="This time is approved, so it can't be changed.")
    wanted = Decimal(str(hours or 0))
    billable = existing[0].is_billable if existing else True
    note = existing[0].note if existing else ""
    for log in existing:
        ctx.db.delete(log)
    ctx.db.flush()
    if wanted > 0:
        ctx.db.add(
            TimeLog(
                project_id=ctx.project.id,
                issue_id=issue.id,
                user_id=ctx.actor.user_id,
                log_date=day,
                hours=_hours(wanted),
                is_billable=billable,
                note=note,
            )
        )
        ctx.db.flush()
    return {"issue_id": issue.id, "log_date": day, "hours": float(wanted) if wanted > 0 else 0.0}


# --- the weekly timesheet -----------------------------------------------------------------
def week_start(day: date) -> date:
    return day - timedelta(days=day.weekday())  # Monday


def _issue_brief(issue: Issue, project: Project, status: Status) -> dict[str, Any]:
    return {
        "id": issue.id,
        "key": issue_key(project, issue),
        "title": issue.title,
        "project": {"key": project.key, "name": project.name},
        "status": {"id": status.id, "name": status.name, "category": status.category},
    }


def timesheet(db: Session, actor: Actor, any_day: date) -> dict[str, Any]:
    """The actor's own week: a row per task they logged time on or are working on."""
    monday = week_start(any_day)
    days = [monday + timedelta(days=n) for n in range(7)]
    logs = db.scalars(
        select(TimeLog).where(
            TimeLog.user_id == actor.user_id,
            TimeLog.log_date >= days[0],
            TimeLog.log_date <= days[-1],
            TimeLog.project_id.in_(visible_project_ids(actor)),
        )
    ).all()
    assigned = db.scalars(
        filtered(actor, IssueFilters(assignee="me", not_done=True))
        .join(Project, Project.id == Issue.project_id)
        .where(Project.is_archived.is_(False))
        .order_by(Issue.due_date.nulls_last(), Issue.priority)
        .limit(40)
    ).all()
    issue_ids = {log.issue_id for log in logs} | {issue.id for issue in assigned}
    rows_by_issue: dict[uuid.UUID, dict[str, Any]] = {}
    if issue_ids:
        for issue, project, status in db.execute(
            select(Issue, Project, Status)
            .join(Project, Project.id == Issue.project_id)
            .join(Status, and_(Status.id == Issue.status_id))
            .where(Issue.id.in_(issue_ids), Issue.deleted_at.is_(None))
            .order_by(Project.key, Issue.number)
        ):
            rows_by_issue[issue.id] = {
                "issue": _issue_brief(issue, project, status),
                "can_log": not project.is_archived,
                "cells": {},
                "total": 0.0,
            }
    day_totals = {day.isoformat(): 0.0 for day in days}
    for log in logs:
        row = rows_by_issue.get(log.issue_id)
        if row is None:
            continue
        key = log.log_date.isoformat()
        cell = row["cells"].setdefault(key, {"hours": 0.0, "approval": log.approval})
        cell["hours"] = round(cell["hours"] + float(log.hours), 2)
        if log.approval == "approved" or cell["approval"] == "approved":
            cell["approval"] = "approved"
        elif log.approval == "rejected":
            cell["approval"] = "rejected"
        if log.approval == "rejected":
            continue  # shown in its cell, but not counted in the totals (B-02)
        row["total"] = round(row["total"] + float(log.hours), 2)
        day_totals[key] = round(day_totals[key] + float(log.hours), 2)
    return {
        "week_start": monday,
        "days": days,
        "rows": list(rows_by_issue.values()),
        "day_totals": day_totals,
        "total": round(sum(day_totals.values()), 2),
    }


# --- approval ---------------------------------------------------------------------------
def _administered(actor: Actor) -> Any:
    """Projects where the actor decides on time: every project for a global admin."""
    if actor.is_admin:
        return select(Project.id)
    return select(ProjectMember.project_id).where(
        ProjectMember.user_id == actor.user_id, ProjectMember.role == "admin"
    )


def approvals(db: Session, actor: Actor, state: str = "pending") -> dict[str, Any]:
    rows = db.execute(
        select(TimeLog, Issue, Project, Status)
        .join(Issue, Issue.id == TimeLog.issue_id)
        .join(Project, Project.id == TimeLog.project_id)
        .join(Status, Status.id == Issue.status_id)
        .where(TimeLog.project_id.in_(_administered(actor)), TimeLog.approval == state)
        .order_by(TimeLog.log_date.desc(), TimeLog.created_at.desc())
        .limit(200)
    ).all()
    users = users_by_id(db, {log.user_id for log, *_ in rows})
    items = [
        log_out(log, users.get(log.user_id), issue=_issue_brief(issue, project, status))
        for log, issue, project, status in rows
    ]
    return {"items": items, "total_hours": round(sum(item["hours"] for item in items), 2)}


def decide(ctx: Ctx, approve: bool) -> dict[str, Any]:
    log: TimeLog = ctx.resource
    log.approval = "approved" if approve else "rejected"
    log.decided_by = ctx.actor.user_id
    log.decided_at = utcnow()
    ctx.db.flush()
    return log_out(log, ctx.db.get(User, log.user_id))


def hours_by_person(db: Session, project: Project) -> list[dict[str, Any]]:
    """Logged hours per person, for the project dashboard. Summed in the database: a busy
    project has tens of thousands of entries."""
    hours = func.sum(TimeLog.hours)
    totals: dict[uuid.UUID, tuple[float, float]] = {
        user_id: (float(total), float(billable or 0))
        for user_id, total, billable in db.execute(
            select(TimeLog.user_id, hours, hours.filter(TimeLog.is_billable))
            .where(TimeLog.project_id == project.id, counted_time())
            .group_by(TimeLog.user_id)
        )
    }
    users = users_by_id(db, set(totals))
    rows = [
        {
            "user": user_brief(users.get(user_id)),
            "hours": round(total, 2),
            "billable_hours": round(billable, 2),
        }
        for user_id, (total, billable) in totals.items()
    ]
    return sorted(rows, key=lambda row: -row["hours"])
