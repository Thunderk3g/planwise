"""Figures over time and across projects, for the charts on the home and project dashboards.

Weeks start on Monday in Planwise's time zone. Hours count only time that was not rejected.
"""

from __future__ import annotations

import uuid
from collections.abc import Collection
from datetime import date, datetime, timedelta, tzinfo
from typing import Any

from sqlalchemy import and_, func, select
from sqlalchemy.orm import Session

from app.models import Issue, Project, Status, TimeLog
from app.services.common import counted_time
from app.services.timelogs import week_start

WEEKS = 8


def _weeks(today: date, count: int = WEEKS) -> list[date]:
    this_week = week_start(today)
    return [this_week - timedelta(weeks=n) for n in range(count - 1, -1, -1)]


def weekly(
    db: Session, project_ids: Collection[uuid.UUID], today: date, tz: tzinfo
) -> list[dict[str, Any]]:
    """For each of the last WEEKS weeks: items created, items finished, and hours logged."""
    weeks = _weeks(today)
    first = weeks[0]
    since = datetime.combine(first, datetime.min.time(), tz)
    rows = {week: {"created": 0, "finished": 0, "hours": 0.0} for week in weeks}

    def bucket(moment: datetime | date | None) -> date | None:
        if moment is None:
            return None
        day = moment.astimezone(tz).date() if isinstance(moment, datetime) else moment
        week = week_start(day)
        return week if week in rows else None

    live = and_(Issue.project_id.in_(project_ids), Issue.deleted_at.is_(None))
    for (created_at,) in db.execute(
        select(Issue.created_at).where(live, Issue.created_at >= since)
    ):
        if (week := bucket(created_at)) is not None:
            rows[week]["created"] += 1
    for (resolved_at,) in db.execute(
        select(Issue.resolved_at).where(live, Issue.resolved_at >= since)
    ):
        if (week := bucket(resolved_at)) is not None:
            rows[week]["finished"] += 1
    for log_date, hours in db.execute(
        select(TimeLog.log_date, func.sum(TimeLog.hours))
        .where(TimeLog.project_id.in_(project_ids), TimeLog.log_date >= first, counted_time())
        .group_by(TimeLog.log_date)
    ):
        if (week := bucket(log_date)) is not None:
            rows[week]["hours"] += float(hours)
    return [
        {"week": week, **values, "hours": round(float(values["hours"]), 2)}
        for week, values in rows.items()
    ]


def by_project(
    db: Session, project_ids: Collection[uuid.UUID], today: date, limit: int = 8
) -> list[dict[str, Any]]:
    """Each live project's items by status group, items overdue, and hours in the last 30 days:
    the projects with the most open work first."""
    projects = {
        p.id: p
        for p in db.scalars(
            select(Project).where(Project.id.in_(project_ids), Project.is_archived.is_(False))
        )
    }
    out = {
        pid: {
            "key": p.key,
            "name": p.name,
            "todo": 0,
            "in_progress": 0,
            "done": 0,
            "overdue": 0,
            "hours_30_days": 0.0,
        }
        for pid, p in projects.items()
    }
    if not out:
        return []
    joined = (
        select(Issue.project_id, Status.category, func.count())
        .join(Status, and_(Status.id == Issue.status_id, Status.project_id == Issue.project_id))
        .where(Issue.project_id.in_(list(out)), Issue.deleted_at.is_(None))
        .group_by(Issue.project_id, Status.category)
    )
    for pid, category, count in db.execute(joined):
        if category in ("todo", "in_progress", "done"):
            out[pid][category] += count
    for pid, count in db.execute(
        select(Issue.project_id, func.count())
        .join(Status, and_(Status.id == Issue.status_id, Status.project_id == Issue.project_id))
        .where(
            Issue.project_id.in_(list(out)),
            Issue.deleted_at.is_(None),
            Status.category != "done",
            Issue.due_date < today,
        )
        .group_by(Issue.project_id)
    ):
        out[pid]["overdue"] = count
    for pid, hours in db.execute(
        select(TimeLog.project_id, func.sum(TimeLog.hours))
        .where(
            TimeLog.project_id.in_(list(out)),
            TimeLog.log_date > today - timedelta(days=30),
            counted_time(),
        )
        .group_by(TimeLog.project_id)
    ):
        out[pid]["hours_30_days"] = round(float(hours), 2)
    rows = sorted(
        out.values(),
        key=lambda r: (-(r["todo"] + r["in_progress"]), -r["done"], r["name"].lower()),
    )
    return rows[:limit]
