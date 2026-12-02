"""The Kanban board and card moves (architecture.md 8, B1, M22)."""

from __future__ import annotations

import hashlib
import uuid
from datetime import timedelta
from typing import Any

from sqlalchemy import and_, func, or_, select, text
from sqlalchemy.orm import Session

from app.authz import Ctx
from app.core.errors import AppError
from app.core.rank import key_between, keys_after
from app.models import Issue, Project, Sprint, Status
from app.services.common import field_error, utcnow
from app.services.issues import (
    _payload,
    _status,
    event,
    issues_out,
    lock_issue,
    require_live,
)
from app.services.notify import notify
from app.services.workflow import lock_project, status_out

COLUMN_LIMIT = 200
MAX_RANK_LENGTH = 48


def active_sprint(db: Session, project: Project) -> Sprint | None:
    if not project.sprints_enabled:
        return None
    return db.scalar(
        select(Sprint).where(Sprint.project_id == project.id, Sprint.state == "active")
    )


def _visible(project: Project, statuses: list[Status], sprint: Sprint | None) -> Any:
    """Issues on the board: not hidden, in the active sprint (if any), and Done ones only
    for the project's done window."""
    cutoff = utcnow() - timedelta(days=project.done_window_days)
    done_ids = [s.id for s in statuses if s.category == "done"]
    conditions = [Issue.project_id == project.id, Issue.deleted_at.is_(None)]
    if sprint is not None:
        conditions.append(Issue.sprint_id == sprint.id)
    if done_ids:
        conditions.append(
            or_(
                Issue.status_id.not_in(done_ids),
                Issue.resolved_at.is_(None),
                Issue.resolved_at >= cutoff,
            )
        )
    return and_(*conditions)


def board(
    ctx: Ctx, *, column_limit: int, show_all: bool, if_none_match: str | None
) -> tuple[str, dict[str, Any] | None]:
    """Returns (etag, body); body is None when the client's copy is current."""
    project = ctx.project
    assert project is not None
    db = ctx.db
    statuses = list(
        db.scalars(select(Status).where(Status.project_id == project.id).order_by(Status.position))
    )
    sprint = None if show_all else active_sprint(db, project)
    where = _visible(project, statuses, sprint)
    count, newest = db.execute(select(func.count(), func.max(Issue.updated_at)).where(where)).one()
    signature = "|".join(
        [
            str(count),
            newest.isoformat() if newest else "-",
            str(column_limit),
            str(sprint.id if sprint else "-"),
            str(project.done_window_days),
            *(f"{s.id}:{s.name}:{s.category}:{s.position}" for s in statuses),
        ]
    )
    etag = '"' + hashlib.sha256(signature.encode()).hexdigest()[:32] + '"'
    if if_none_match and if_none_match.strip() == etag:
        return etag, None

    totals = dict(
        db.execute(
            select(Issue.status_id, func.count()).where(where).group_by(Issue.status_id)
        ).all()
    )
    columns = []
    cards: list[Issue] = []
    for status in statuses:
        rows = db.scalars(
            select(Issue)
            .where(where, Issue.status_id == status.id)
            .order_by(Issue.rank)
            .limit(column_limit)
        ).all()
        cards.extend(rows)
        columns.append(
            {
                **status_out(status),
                "issue_ids": [r.id for r in rows],
                "total": totals.get(status.id, 0),
            }
        )
    return etag, {
        "columns": columns,
        "issues": issues_out(db, cards),
        "sprint": {"id": sprint.id, "name": sprint.name, "end_date": sprint.end_date}
        if sprint
        else None,
        "done_window_days": project.done_window_days,
    }


def _neighbour(
    db: Session, project_id: uuid.UUID, issue_id: uuid.UUID, moving: Issue, field: str
) -> Issue:
    other = db.get(Issue, issue_id)
    if other is None or other.project_id != project_id or other.id == moving.id:
        raise field_error(field, "Choose a card from this project.")
    return other


def _next_after(
    db: Session, project_id: uuid.UUID, rank: str | None, exclude: uuid.UUID
) -> str | None:
    query = select(func.min(Issue.rank)).where(Issue.project_id == project_id, Issue.id != exclude)
    if rank is not None:
        query = query.where(Issue.rank > rank)
    return db.scalar(query)


def _previous_before(
    db: Session, project_id: uuid.UUID, rank: str, exclude: uuid.UUID
) -> str | None:
    return db.scalar(
        select(func.max(Issue.rank)).where(
            Issue.project_id == project_id, Issue.id != exclude, Issue.rank < rank
        )
    )


def rebalance(db: Session, project_id: uuid.UUID) -> None:
    """Give every issue a short key again, keeping the order (architecture.md 8)."""
    db.execute(text("SET CONSTRAINTS uq_issues_project_id_rank DEFERRED"))
    issues = db.scalars(
        select(Issue).where(Issue.project_id == project_id).order_by(Issue.rank)
    ).all()
    for issue, key in zip(issues, keys_after(None, len(issues)), strict=True):
        issue.rank = key
    db.flush()


def _rank_for(
    db: Session,
    project_id: uuid.UUID,
    issue: Issue,
    status_id: uuid.UUID,
    after_id: uuid.UUID | None,
    before_id: uuid.UUID | None,
) -> str:
    if after_id is not None:
        low: str | None = _neighbour(db, project_id, after_id, issue, "after_id").rank
        high = _next_after(db, project_id, low, issue.id)
        if before_id is not None:
            before_rank = _neighbour(db, project_id, before_id, issue, "before_id").rank
            if high is None or before_rank < high:
                high = before_rank
    elif before_id is not None:
        high = _neighbour(db, project_id, before_id, issue, "before_id").rank
        low = _previous_before(db, project_id, high, issue.id)
    else:
        # Bottom of the column (or of the project when the column is empty).
        low = db.scalar(
            select(func.max(Issue.rank)).where(
                Issue.project_id == project_id, Issue.status_id == status_id, Issue.id != issue.id
            )
        ) or db.scalar(
            select(func.max(Issue.rank)).where(Issue.project_id == project_id, Issue.id != issue.id)
        )
        high = _next_after(db, project_id, low, issue.id)
    if low is not None and high is not None and low >= high:
        raise AppError(
            "conflict",
            message="The board changed while you were moving the card. It has been refreshed.",
        )
    return key_between(low, high)


def move(
    ctx: Ctx, status_id: uuid.UUID, after_id: uuid.UUID | None, before_id: uuid.UUID | None
) -> Issue:
    project = ctx.project
    assert project is not None
    db = ctx.db
    lock_project(db, project.id)
    issue = lock_issue(db, ctx.resource)
    require_live(issue)
    new_status = _status(db, project.id, status_id)
    rank = _rank_for(db, project.id, issue, new_status.id, after_id, before_id)
    if len(rank) > MAX_RANK_LENGTH:
        rebalance(db, project.id)
        rank = _rank_for(db, project.id, issue, new_status.id, after_id, before_id)
    issue.rank = rank
    if new_status.id != issue.status_id:
        old_status = db.get(Status, issue.status_id)
        assert old_status is not None
        event(
            db,
            issue,
            ctx.actor.user_id,
            "field_changed",
            "status",
            {"id": str(old_status.id), "name": old_status.name},
            {"id": str(new_status.id), "name": new_status.name},
        )
        issue.status_id = new_status.id
        if new_status.category == "done" and old_status.category != "done":
            issue.resolved_at = utcnow()
        elif new_status.category != "done":
            issue.resolved_at = None
        notify(
            db,
            ctx.settings,
            kind="status_changed",
            recipients=[issue.assignee_id, issue.reporter_id],
            actor_id=ctx.actor.user_id,
            project_id=project.id,
            issue_id=issue.id,
            payload=_payload(project, issue, ctx.actor, status=new_status.name),
        )
    issue.updated_at = utcnow()
    db.flush()
    return issue
