"""Planning: phases, task lists, the project outline with roll-up, dependencies and the
project's documents.

Roll-up is computed on read and stored nowhere. The rule is the same everywhere:
progress = finished leaf tasks / leaf tasks, where a leaf is a task with no live sub-tasks.
Hours and dates roll up from sub-task to task, task list, phase and project.
"""

from __future__ import annotations

import uuid
from collections.abc import Iterable
from datetime import date
from typing import Any

from sqlalchemy import func, select, update
from sqlalchemy.orm import Session

from app.authz import Ctx
from app.core.errors import AppError
from app.core.text import clean_line, parse_issue_key
from app.models import (
    Attachment,
    Issue,
    IssueDependency,
    Phase,
    Project,
    TaskList,
    User,
)
from app.services.attachments import attachment_out
from app.services.common import field_error, user_brief, users_by_id, utcnow
from app.services.issues import event, issue_key, issues_out, require_live
from app.services.projects import is_member

OUTLINE_LIMIT = 500


# --- roll-up ----------------------------------------------------------------------------
def rollup(tasks: Iterable[dict[str, Any]]) -> dict[str, Any]:
    """Progress, hours and dates for a set of serialised tasks (`issue_out` dicts)."""
    tasks = list(tasks)
    leaves = [t for t in tasks if not t["subtasks"]["total"]]
    done = sum(1 for t in leaves if t["status"]["category"] == "done")
    # A parent's own estimate counts only when none of its sub-tasks carries one.
    covered = {t["parent_task"]["id"] for t in tasks if t["parent_task"] and t["estimate_hours"]}
    estimate = sum(
        t["estimate_hours"] for t in tasks if t["estimate_hours"] and t["id"] not in covered
    )
    starts = [t["start_date"] or t["due_date"] for t in tasks if t["start_date"] or t["due_date"]]
    ends = [t["due_date"] or t["start_date"] for t in tasks if t["start_date"] or t["due_date"]]
    return {
        "task_count": len(leaves),
        "done_count": done,
        "percent_complete": round(100 * done / len(leaves)) if leaves else 0,
        "estimate_hours": round(estimate, 2),
        "logged_hours": round(sum(t["logged_hours"] for t in tasks), 2),
        "start_date": min(starts) if starts else None,
        "end_date": max(ends) if ends else None,
    }


# --- phases and task lists ----------------------------------------------------------------
def phase_out(phase: Phase, owner: User | None = None, **extra: Any) -> dict[str, Any]:
    return {
        "id": phase.id,
        "name": phase.name,
        "owner": user_brief(owner),
        "start_date": phase.start_date,
        "end_date": phase.end_date,
        "position": phase.position,
        **extra,
    }


def task_list_out(task_list: TaskList, **extra: Any) -> dict[str, Any]:
    return {
        "id": task_list.id,
        "name": task_list.name,
        "phase_id": task_list.phase_id,
        "position": task_list.position,
        **extra,
    }


def _name(value: str | None, what: str) -> str:
    name = clean_line(value or "")
    if not name:
        raise field_error("name", f"Give the {what} a name.")
    return name[:120]


def _dates(start: date | None, end: date | None) -> None:
    if start and end and end < start:
        raise field_error("end_date", "The end date must be on or after the start date.")


def _owner(db: Session, project_id: uuid.UUID, user_id: uuid.UUID | None) -> uuid.UUID | None:
    if user_id is not None and not is_member(db, project_id, user_id):
        raise field_error("owner_id", "Choose someone who is a member of this project.")
    return user_id


def _next_position(db: Session, model: Any, project_id: uuid.UUID) -> int:
    highest = db.scalar(select(func.max(model.position)).where(model.project_id == project_id))
    return 0 if highest is None else highest + 1


def insert_phase(
    db: Session,
    project_id: uuid.UUID,
    name: str,
    *,
    owner_id: uuid.UUID | None = None,
    start_date: date | None = None,
    end_date: date | None = None,
) -> Phase:
    _dates(start_date, end_date)
    phase = Phase(
        project_id=project_id,
        name=_name(name, "phase"),
        owner_id=owner_id,
        start_date=start_date,
        end_date=end_date,
        position=_next_position(db, Phase, project_id),
    )
    db.add(phase)
    db.flush()
    return phase


def insert_task_list(
    db: Session, project_id: uuid.UUID, name: str, phase_id: uuid.UUID | None = None
) -> TaskList:
    task_list = TaskList(
        project_id=project_id,
        name=_name(name, "task list"),
        phase_id=phase_id,
        position=_next_position(db, TaskList, project_id),
    )
    db.add(task_list)
    db.flush()
    return task_list


def create_phase(ctx: Ctx, data: dict[str, Any]) -> dict[str, Any]:
    assert ctx.project is not None
    owner_id = _owner(ctx.db, ctx.project.id, data.get("owner_id"))
    phase = insert_phase(
        ctx.db,
        ctx.project.id,
        data.get("name") or "",
        owner_id=owner_id,
        start_date=data.get("start_date"),
        end_date=data.get("end_date"),
    )
    return phase_out(phase, ctx.db.get(User, owner_id) if owner_id else None)


def update_phase(ctx: Ctx, data: dict[str, Any]) -> dict[str, Any]:
    assert ctx.project is not None
    phase: Phase = ctx.resource
    if "name" in data and data["name"] is not None:
        phase.name = _name(data["name"], "phase")
    if "owner_id" in data:
        phase.owner_id = _owner(ctx.db, ctx.project.id, data["owner_id"])
    if "start_date" in data:
        phase.start_date = data["start_date"]
    if "end_date" in data:
        phase.end_date = data["end_date"]
    _dates(phase.start_date, phase.end_date)
    phase.updated_at = utcnow()
    ctx.db.flush()
    return phase_out(phase, ctx.db.get(User, phase.owner_id) if phase.owner_id else None)


def delete_phase(ctx: Ctx) -> None:
    """The phase's task lists stay, outside any phase."""
    phase: Phase = ctx.resource
    ctx.db.execute(update(TaskList).where(TaskList.phase_id == phase.id).values(phase_id=None))
    ctx.db.delete(phase)
    ctx.db.flush()


def _phase_id(db: Session, project_id: uuid.UUID, phase_id: uuid.UUID | None) -> uuid.UUID | None:
    if phase_id is None:
        return None
    phase = db.get(Phase, phase_id)
    if phase is None or phase.project_id != project_id:
        raise field_error("phase_id", "Choose a phase from this project.")
    return phase.id


def create_task_list(ctx: Ctx, data: dict[str, Any]) -> dict[str, Any]:
    assert ctx.project is not None
    phase_id = _phase_id(ctx.db, ctx.project.id, data.get("phase_id"))
    return task_list_out(insert_task_list(ctx.db, ctx.project.id, data.get("name") or "", phase_id))


def update_task_list(ctx: Ctx, data: dict[str, Any]) -> dict[str, Any]:
    assert ctx.project is not None
    task_list: TaskList = ctx.resource
    if "name" in data and data["name"] is not None:
        task_list.name = _name(data["name"], "task list")
    if "phase_id" in data:
        task_list.phase_id = _phase_id(ctx.db, ctx.project.id, data["phase_id"])
    task_list.updated_at = utcnow()
    ctx.db.flush()
    return task_list_out(task_list)


def delete_task_list(ctx: Ctx) -> None:
    """The list's tasks stay in the project, outside any list."""
    task_list: TaskList = ctx.resource
    ctx.db.execute(
        update(Issue).where(Issue.task_list_id == task_list.id).values(task_list_id=None)
    )
    ctx.db.delete(task_list)
    ctx.db.flush()


# --- outline ----------------------------------------------------------------------------
def outline(db: Session, project: Project) -> dict[str, Any]:
    """Everything the Tasks tree and the Gantt need, in one response."""
    phases = db.scalars(
        select(Phase).where(Phase.project_id == project.id).order_by(Phase.position, Phase.name)
    ).all()
    task_lists = db.scalars(
        select(TaskList)
        .where(TaskList.project_id == project.id)
        .order_by(TaskList.position, TaskList.name)
    ).all()
    issues = db.scalars(
        select(Issue)
        .where(Issue.project_id == project.id, Issue.deleted_at.is_(None))
        .order_by(Issue.rank)
        .limit(OUTLINE_LIMIT + 1)
    ).all()
    truncated = len(issues) > OUTLINE_LIMIT
    tasks = issues_out(db, issues[:OUTLINE_LIMIT])
    shown = {t["id"] for t in tasks}
    dependencies = [
        {"predecessor_id": before, "successor_id": after}
        for before, after in db.execute(
            select(IssueDependency.predecessor_id, IssueDependency.successor_id).where(
                IssueDependency.project_id == project.id
            )
        )
        if before in shown and after in shown
    ]
    owners = users_by_id(db, {p.owner_id for p in phases})
    by_list: dict[uuid.UUID | None, list[dict[str, Any]]] = {}
    for task in tasks:
        by_list.setdefault(task["task_list"]["id"] if task["task_list"] else None, []).append(task)
    lists_by_phase: dict[uuid.UUID | None, list[TaskList]] = {}
    for task_list in task_lists:
        lists_by_phase.setdefault(task_list.phase_id, []).append(task_list)

    def phase_tasks(phase_id: uuid.UUID) -> list[dict[str, Any]]:
        return [t for tl in lists_by_phase.get(phase_id, []) for t in by_list.get(tl.id, [])]

    return {
        "project": {
            "key": project.key,
            "start_date": project.start_date,
            "end_date": project.end_date,
            "rollup": rollup(tasks),
        },
        "phases": [
            phase_out(p, owners.get(p.owner_id), rollup=rollup(phase_tasks(p.id))) for p in phases
        ],
        "task_lists": [task_list_out(t, rollup=rollup(by_list.get(t.id, []))) for t in task_lists],
        "tasks": tasks,
        "dependencies": dependencies,
        "truncated": truncated,
    }


# --- dependencies -----------------------------------------------------------------------
def _reaches(db: Session, project_id: uuid.UUID, start: uuid.UUID, target: uuid.UUID) -> bool:
    """True when `target` is `start` or comes somewhere before it."""
    edges: dict[uuid.UUID, list[uuid.UUID]] = {}
    for before, after in db.execute(
        select(IssueDependency.predecessor_id, IssueDependency.successor_id).where(
            IssueDependency.project_id == project_id
        )
    ):
        edges.setdefault(after, []).append(before)
    seen, queue = set(), [start]
    while queue:
        current = queue.pop()
        if current == target:
            return True
        if current in seen:
            continue
        seen.add(current)
        queue.extend(edges.get(current, []))
    return False


def add_dependency(ctx: Ctx, predecessor_key: str) -> Issue:
    """This task waits for another: the other must finish before this one starts."""
    assert ctx.project is not None
    db, project, issue = ctx.db, ctx.project, ctx.resource
    require_live(issue)
    parsed = parse_issue_key(predecessor_key or "")
    predecessor = (
        db.scalar(
            select(Issue).where(
                Issue.project_id == project.id,
                Issue.number == parsed[1],
                Issue.deleted_at.is_(None),
            )
        )
        if parsed and parsed[0] == project.key
        else None
    )
    if predecessor is None:
        raise field_error(
            "predecessor_key", f"Choose a task from this project, like {project.key}-12."
        )
    if predecessor.id == issue.id:
        raise field_error("predecessor_key", "A task can't wait for itself.")
    if db.get(IssueDependency, (predecessor.id, issue.id)) is not None:
        raise field_error("predecessor_key", "That link is already there.")
    if _reaches(db, project.id, predecessor.id, issue.id):
        raise field_error(
            "predecessor_key",
            f"{issue_key(project, predecessor)} already waits for this task, "
            "so this would go in a circle.",
        )
    db.add(
        IssueDependency(project_id=project.id, predecessor_id=predecessor.id, successor_id=issue.id)
    )
    event(
        db,
        issue,
        ctx.actor.user_id,
        "field_changed",
        "dependency",
        None,
        {"key": issue_key(project, predecessor), "title": predecessor.title},
    )
    issue.updated_at = utcnow()
    db.flush()
    return issue


def remove_dependency(ctx: Ctx, predecessor_id: uuid.UUID) -> Issue:
    assert ctx.project is not None
    db, project, issue = ctx.db, ctx.project, ctx.resource
    link = db.get(IssueDependency, (predecessor_id, issue.id))
    if link is None or link.project_id != project.id:
        raise AppError("not_found", message="That link is no longer there.")
    predecessor = db.get(Issue, predecessor_id)
    db.delete(link)
    event(
        db,
        issue,
        ctx.actor.user_id,
        "field_changed",
        "dependency",
        {"key": issue_key(project, predecessor), "title": predecessor.title}
        if predecessor
        else None,
        None,
    )
    issue.updated_at = utcnow()
    db.flush()
    return issue


# --- documents --------------------------------------------------------------------------
def documents(db: Session, project: Project) -> list[dict[str, Any]]:
    """Every file attached to a task or comment in the project, newest first."""
    rows = db.execute(
        select(Attachment, Issue)
        .join(Issue, Issue.id == Attachment.issue_id)
        .where(
            Attachment.project_id == project.id,
            Attachment.state == "attached",
            Issue.deleted_at.is_(None),
        )
        .order_by(Attachment.created_at.desc())
        .limit(500)
    ).all()
    users = users_by_id(db, {a.uploaded_by for a, _ in rows})
    return [
        {
            **attachment_out(attachment, users.get(attachment.uploaded_by)),
            "issue": {"key": issue_key(project, issue), "title": issue.title},
        }
        for attachment, issue in rows
    ]
