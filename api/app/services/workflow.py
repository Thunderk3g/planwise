"""Per-project statuses and labels (architecture.md A9).

Every project keeps at least one status in To Do and one in Done. A status can only be
deleted once its items have moved (the caller may name a status to move them to).
"""

from __future__ import annotations

import uuid
from typing import Any

from sqlalchemy import func, select, update
from sqlalchemy.orm import Session

from app.authz import Ctx
from app.core.errors import AppError
from app.models import Issue, IssueEvent, Label, Project, Status
from app.services.common import field_error, utcnow
from app.services.projects import check_name

LABEL_COLORS = ("gray", "red", "orange", "yellow", "green", "teal", "blue", "purple", "pink")
CATEGORY_NAMES = {"todo": "To Do", "in_progress": "In Progress", "done": "Done"}


def lock_project(db: Session, project_id: uuid.UUID) -> Project:
    """Serialises issue numbers, ranks, status changes and sprint changes (M23)."""
    # populate_existing: the row may already be loaded (by the policy check) with values
    # from before the lock was taken; re-read it under the lock.
    return db.execute(
        select(Project)
        .where(Project.id == project_id)
        .with_for_update()
        .execution_options(populate_existing=True)
    ).scalar_one()


def status_out(status: Status, count: int | None = None) -> dict[str, Any]:
    out: dict[str, Any] = {
        "id": status.id,
        "name": status.name,
        "category": status.category,
        "position": status.position,
    }
    if count is not None:
        out["issue_count"] = count
    return out


def list_statuses(
    db: Session, project_id: uuid.UUID, *, counts: bool = False
) -> list[dict[str, Any]]:
    statuses = db.scalars(
        select(Status).where(Status.project_id == project_id).order_by(Status.position)
    ).all()
    if not counts:
        return [status_out(s) for s in statuses]
    numbers = dict(
        db.execute(
            select(Issue.status_id, func.count())
            .where(Issue.project_id == project_id, Issue.deleted_at.is_(None))
            .group_by(Issue.status_id)
        ).all()
    )
    return [status_out(s, numbers.get(s.id, 0)) for s in statuses]


def _check_unique(
    db: Session, model: Any, project_id: uuid.UUID, name: str, skip: uuid.UUID | None
) -> None:
    query = select(model.id).where(
        model.project_id == project_id, func.lower(model.name) == name.lower()
    )
    if skip is not None:
        query = query.where(model.id != skip)
    if db.scalar(query):
        raise AppError("conflict", message=f"There is already one called “{name}”.")


def _category_counts(db: Session, project_id: uuid.UUID) -> dict[str, int]:
    return dict(
        db.execute(
            select(Status.category, func.count())
            .where(Status.project_id == project_id)
            .group_by(Status.category)
        ).all()
    )


def create_status(ctx: Ctx, name: str, category: str) -> dict[str, Any]:
    assert ctx.project is not None
    lock_project(ctx.db, ctx.project.id)
    name = check_name(name, max_length=40)
    _check_unique(ctx.db, Status, ctx.project.id, name, None)
    position = ctx.db.scalar(
        select(func.coalesce(func.max(Status.position), -1)).where(
            Status.project_id == ctx.project.id
        )
    )
    status = Status(
        project_id=ctx.project.id, name=name, category=category, position=int(position) + 1
    )
    ctx.db.add(status)
    ctx.db.flush()
    return status_out(status, 0)


def update_status(ctx: Ctx, changes: dict[str, Any]) -> dict[str, Any]:
    status: Status = ctx.resource
    assert ctx.project is not None
    lock_project(ctx.db, ctx.project.id)
    if "name" in changes and changes["name"] is not None:
        name = check_name(changes["name"], max_length=40)
        _check_unique(ctx.db, Status, ctx.project.id, name, status.id)
        status.name = name
    new_category = changes.get("category")
    if new_category and new_category != status.category:
        counts = _category_counts(ctx.db, ctx.project.id)
        if status.category in ("todo", "done") and counts.get(status.category, 0) <= 1:
            raise AppError(
                "conflict",
                message=f"Every project needs a {CATEGORY_NAMES[status.category]} status.",
            )
        now = utcnow()
        if new_category == "done":
            ctx.db.execute(
                update(Issue)
                .where(Issue.status_id == status.id, Issue.resolved_at.is_(None))
                .values(resolved_at=now)
            )
        elif status.category == "done":
            ctx.db.execute(
                update(Issue).where(Issue.status_id == status.id).values(resolved_at=None)
            )
        status.category = new_category
    ctx.db.flush()
    return status_out(status)


def reorder_statuses(ctx: Ctx, status_ids: list[uuid.UUID]) -> list[dict[str, Any]]:
    assert ctx.project is not None
    lock_project(ctx.db, ctx.project.id)
    statuses = {
        s.id: s for s in ctx.db.scalars(select(Status).where(Status.project_id == ctx.project.id))
    }
    if set(status_ids) != set(statuses) or len(status_ids) != len(statuses):
        raise field_error("status_ids", "List every status of this project exactly once.")
    for position, status_id in enumerate(status_ids):
        statuses[status_id].position = position
    ctx.db.flush()
    return list_statuses(ctx.db, ctx.project.id, counts=True)


def delete_status(ctx: Ctx, move_to: uuid.UUID | None) -> None:
    status: Status = ctx.resource
    assert ctx.project is not None
    lock_project(ctx.db, ctx.project.id)
    counts = _category_counts(ctx.db, ctx.project.id)
    if status.category in ("todo", "done") and counts.get(status.category, 0) <= 1:
        raise AppError(
            "conflict",
            message=f"Every project needs at least one {CATEGORY_NAMES[status.category]} status.",
        )
    in_use = ctx.db.scalars(select(Issue).where(Issue.status_id == status.id)).all()
    if in_use:
        if move_to is None:
            raise AppError(
                "conflict",
                message=f"{len(in_use)} items use this status. Choose where to move them first.",
                details={"issue_count": len(in_use)},
            )
        target = ctx.db.get(Status, move_to)
        if target is None or target.project_id != ctx.project.id or target.id == status.id:
            raise field_error("move_to", "Choose another status from this project.")
        now = utcnow()
        for issue in in_use:
            issue.status_id = target.id
            if target.category == "done":
                issue.resolved_at = issue.resolved_at or now
            else:
                issue.resolved_at = None
            ctx.db.add(
                IssueEvent(
                    project_id=ctx.project.id,
                    issue_id=issue.id,
                    actor_id=ctx.actor.user_id,
                    kind="field_changed",
                    field="status",
                    old_value={"id": str(status.id), "name": status.name},
                    new_value={"id": str(target.id), "name": target.name},
                )
            )
        ctx.db.flush()
    ctx.db.delete(status)
    ctx.db.flush()
    remaining = ctx.db.scalars(
        select(Status).where(Status.project_id == ctx.project.id).order_by(Status.position)
    ).all()
    for position, item in enumerate(remaining):
        item.position = position


# --- labels ---------------------------------------------------------------------------
def label_out(label: Label, count: int | None = None) -> dict[str, Any]:
    out: dict[str, Any] = {"id": label.id, "name": label.name, "color": label.color}
    if count is not None:
        out["issue_count"] = count
    return out


def list_labels(db: Session, project_id: uuid.UUID) -> list[dict[str, Any]]:
    from app.models import IssueLabel

    counts = dict(
        db.execute(
            select(IssueLabel.label_id, func.count())
            .join(Issue, Issue.id == IssueLabel.issue_id)
            .where(IssueLabel.project_id == project_id, Issue.deleted_at.is_(None))
            .group_by(IssueLabel.label_id)
        ).all()
    )
    labels = db.scalars(
        select(Label).where(Label.project_id == project_id).order_by(func.lower(Label.name))
    )
    return [label_out(label, counts.get(label.id, 0)) for label in labels]


def _color(value: str | None) -> str:
    color = value or "gray"
    if color not in LABEL_COLORS:
        raise field_error("color", "Choose one of the listed colours.")
    return color


def create_label(ctx: Ctx, name: str, color: str | None) -> dict[str, Any]:
    assert ctx.project is not None
    name = check_name(name, max_length=40)
    _check_unique(ctx.db, Label, ctx.project.id, name, None)
    label = Label(project_id=ctx.project.id, name=name, color=_color(color))
    ctx.db.add(label)
    ctx.db.flush()
    return label_out(label, 0)


def update_label(ctx: Ctx, changes: dict[str, Any]) -> dict[str, Any]:
    label: Label = ctx.resource
    assert ctx.project is not None
    if changes.get("name") is not None:
        name = check_name(changes["name"], max_length=40)
        _check_unique(ctx.db, Label, ctx.project.id, name, label.id)
        label.name = name
    if changes.get("color") is not None:
        label.color = _color(changes["color"])
    ctx.db.flush()
    return label_out(label)


def delete_label(ctx: Ctx) -> None:
    ctx.db.delete(ctx.resource)
    ctx.db.flush()
