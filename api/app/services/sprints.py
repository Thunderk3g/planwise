"""Sprints (architecture.md 8, M23, A8): planned -> active -> completed.

A planned sprint can be deleted; a completed one is final; at most one is active per
project. Completing carries every unfinished item (status category not Done at that
moment) to a chosen planned sprint or back to the backlog, each with a history entry.
Nothing happens automatically when the end date passes.
"""

from __future__ import annotations

import uuid
from datetime import date
from typing import Any

from sqlalchemy import and_, case, func, select, update
from sqlalchemy.orm import Session

from app.authz import Ctx
from app.core.errors import AppError
from app.core.text import clean, clean_line
from app.models import Issue, Sprint, Status
from app.services.common import field_error, utcnow
from app.services.issues import event
from app.services.workflow import lock_project


def sprint_out(sprint: Sprint, total: int = 0, done: int = 0, points: int = 0) -> dict[str, Any]:
    return {
        "id": sprint.id,
        "name": sprint.name,
        "goal": sprint.goal,
        "state": sprint.state,
        "start_date": sprint.start_date,
        "end_date": sprint.end_date,
        "started_at": sprint.started_at,
        "completed_at": sprint.completed_at,
        "issue_count": total,
        "done_count": done,
        "points": points,
    }


def list_sprints(db: Session, project_id: uuid.UUID) -> list[dict[str, Any]]:
    counts = {
        row.sprint_id: row
        for row in db.execute(
            select(
                Issue.sprint_id,
                func.count().label("total"),
                func.count().filter(Status.category == "done").label("done"),
                func.coalesce(func.sum(Issue.story_points), 0).label("points"),
            )
            .join(Status, and_(Status.id == Issue.status_id, Status.project_id == Issue.project_id))
            .where(
                Issue.project_id == project_id,
                Issue.deleted_at.is_(None),
                Issue.sprint_id.is_not(None),
            )
            .group_by(Issue.sprint_id)
        )
    }
    order = case({"active": 0, "planned": 1, "completed": 2}, value=Sprint.state)
    sprints = db.scalars(
        select(Sprint)
        .where(Sprint.project_id == project_id)
        .order_by(
            order, Sprint.start_date.nulls_last(), Sprint.completed_at.desc(), Sprint.created_at
        )
    ).all()
    out = []
    for sprint in sprints:
        row = counts.get(sprint.id)
        out.append(
            sprint_out(
                sprint,
                row.total if row else 0,
                row.done if row else 0,
                int(row.points) if row else 0,
            )
        )
    return out


def _dates(start: date | None, end: date | None) -> None:
    if start and end and end < start:
        raise field_error("end_date", "The end date must be on or after the start date.")


def _require_enabled(ctx: Ctx) -> None:
    assert ctx.project is not None
    if not ctx.project.sprints_enabled:
        raise AppError(
            "conflict", message="Sprints are turned off for this project. Turn them on in Settings."
        )


def create_sprint(ctx: Ctx, data: dict[str, Any]) -> dict[str, Any]:
    assert ctx.project is not None
    _require_enabled(ctx)
    name = clean_line(data.get("name") or "")
    if not name:
        raise field_error("name", "Give the sprint a name.")
    _dates(data.get("start_date"), data.get("end_date"))
    sprint = Sprint(
        project_id=ctx.project.id,
        name=name[:80],
        goal=clean(data.get("goal") or "")[:2000],
        start_date=data.get("start_date"),
        end_date=data.get("end_date"),
    )
    ctx.db.add(sprint)
    ctx.db.flush()
    return sprint_out(sprint)


def update_sprint(ctx: Ctx, data: dict[str, Any]) -> dict[str, Any]:
    sprint: Sprint = ctx.resource
    if sprint.state == "completed":
        raise AppError("conflict", message="A completed sprint can't be changed.")
    if "name" in data and data["name"] is not None:
        name = clean_line(data["name"])
        if not name:
            raise field_error("name", "Give the sprint a name.")
        sprint.name = name[:80]
    if "goal" in data:
        sprint.goal = clean(data["goal"] or "")[:2000]
    if "start_date" in data:
        sprint.start_date = data["start_date"]
    if "end_date" in data:
        sprint.end_date = data["end_date"]
    _dates(sprint.start_date, sprint.end_date)
    ctx.db.flush()
    return sprint_out(sprint)


def _locked_sprint(ctx: Ctx) -> Sprint:
    """The sprint as it is now, read under the project lock. The copy the permission check
    loaded may be out of date by the time the lock is granted (someone else started,
    completed or deleted the sprint while this request waited)."""
    assert ctx.project is not None
    lock_project(ctx.db, ctx.project.id)
    sprint = ctx.db.execute(
        select(Sprint).where(Sprint.id == ctx.resource.id).execution_options(populate_existing=True)
    ).scalar_one_or_none()
    if sprint is None:
        raise AppError("not_found")
    return sprint


def start_sprint(ctx: Ctx) -> dict[str, Any]:
    assert ctx.project is not None
    _require_enabled(ctx)
    sprint = _locked_sprint(ctx)
    if sprint.state != "planned":
        raise AppError("conflict", message="Only a planned sprint can be started.")
    active = ctx.db.scalar(
        select(Sprint).where(Sprint.project_id == ctx.project.id, Sprint.state == "active")
    )
    if active is not None:
        raise AppError(
            "conflict", message=f"Complete “{active.name}” before starting another sprint."
        )
    sprint.state = "active"
    sprint.started_at = utcnow()
    sprint.start_date = sprint.start_date or utcnow().astimezone(ctx.settings.tz).date()
    ctx.db.flush()
    return sprint_out(sprint)


def complete_sprint(ctx: Ctx, carry_to: uuid.UUID | None) -> dict[str, Any]:
    assert ctx.project is not None
    sprint = _locked_sprint(ctx)
    if sprint.state != "active":
        raise AppError("conflict", message="Only the active sprint can be completed.")
    target = None
    if carry_to is not None:
        target = ctx.db.get(Sprint, carry_to)
        if target is None or target.project_id != ctx.project.id or target.state != "planned":
            raise field_error(
                "carry_to", "Choose a planned sprint from this project, or the backlog."
            )
    unfinished = ctx.db.scalars(
        select(Issue)
        .join(Status, and_(Status.id == Issue.status_id, Status.project_id == Issue.project_id))
        .where(Issue.sprint_id == sprint.id, Issue.deleted_at.is_(None), Status.category != "done")
    ).all()
    new_value = (
        {"id": str(target.id), "name": target.name}
        if target
        else {"id": None, "name": "the backlog"}
    )
    for issue in unfinished:
        issue.sprint_id = target.id if target else None
        event(
            ctx.db,
            issue,
            ctx.actor.user_id,
            "sprint_carried_over",
            "sprint",
            {"id": str(sprint.id), "name": sprint.name},
            new_value,
        )
    sprint.state = "completed"
    sprint.completed_at = utcnow()
    ctx.db.flush()
    return {**sprint_out(sprint), "carried_over": len(unfinished)}


def delete_sprint(ctx: Ctx) -> None:
    sprint = _locked_sprint(ctx)
    if sprint.state != "planned":
        raise AppError("conflict", message="Only a planned sprint can be deleted.")
    ctx.db.execute(update(Issue).where(Issue.sprint_id == sprint.id).values(sprint_id=None))
    ctx.db.delete(sprint)
    ctx.db.flush()
