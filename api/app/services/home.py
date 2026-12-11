"""The home dashboard: one person's view across every project they can see."""

from __future__ import annotations

from datetime import date, timedelta
from typing import Any

from sqlalchemy import func, select, true
from sqlalchemy.orm import Session

from app.authz import visible_project_ids
from app.config import Settings
from app.core.session import Actor
from app.models import Issue, IssueEvent, Phase, Project, TimeLog, User
from app.services.common import counted_time, utcnow
from app.services.issues import IssueFilters, filtered, issues_out
from app.services.projects import list_projects
from app.services.timelogs import _administered, week_start
from app.services.trends import by_project, weekly

RECENT = 12  # history entries shown on the home page


def home(db: Session, actor: Actor, settings: Settings) -> dict[str, Any]:
    today = utcnow().astimezone(settings.tz).date()
    visible = visible_project_ids(actor)
    mine = (
        filtered(actor, IssueFilters(assignee="me", not_done=True))
        .join(Project, Project.id == Issue.project_id)
        .where(Project.is_archived.is_(False))
    )

    def count(query: Any) -> int:
        return db.scalar(select(func.count()).select_from(query.subquery())) or 0

    overdue_query = mine.where(Issue.due_date < today)
    week_query = mine.where(Issue.due_date >= today, Issue.due_date <= today + timedelta(days=7))
    tasks = db.scalars(mine.order_by(Issue.due_date.nulls_last(), Issue.priority).limit(8)).all()

    monday = week_start(today)
    days = [monday + timedelta(days=n) for n in range(7)]
    logged: dict[date, float] = {
        day: float(hours)
        for day, hours in db.execute(
            select(TimeLog.log_date, func.sum(TimeLog.hours))
            .where(
                TimeLog.user_id == actor.user_id,
                TimeLog.log_date >= days[0],
                TimeLog.log_date <= days[-1],
                TimeLog.project_id.in_(visible),
                counted_time(),
            )
            .group_by(TimeLog.log_date)
        )
    }
    pending = (
        db.scalar(
            select(func.count())
            .select_from(TimeLog)
            .where(TimeLog.project_id.in_(_administered(actor)), TimeLog.approval == "pending")
        )
        or 0
    )

    phases = db.execute(
        select(Phase, Project.key, Project.name)
        .join(Project, Project.id == Phase.project_id)
        .where(
            Phase.project_id.in_(visible),
            Project.is_archived.is_(False),
            Phase.end_date >= today,
            Phase.end_date <= today + timedelta(days=21),
        )
        .order_by(Phase.end_date)
        .limit(6)
    ).all()

    # The newest history entries: the newest few of each project, then the newest of those.
    # Sorting every entry of every visible project took most of this page's time, and the
    # history only grows.
    newest = (
        select(IssueEvent.id, IssueEvent.created_at)
        .join(Issue, Issue.id == IssueEvent.issue_id)
        .where(IssueEvent.project_id == Project.id, Issue.deleted_at.is_(None))
        .order_by(IssueEvent.created_at.desc())
        .limit(RECENT)
        .correlate(Project)
        .lateral("newest")
    )
    recent_ids = db.scalars(
        select(newest.c.id)
        .select_from(Project)
        .join(newest, true())
        .where(Project.id.in_(visible))
        .order_by(newest.c.created_at.desc())
        .limit(RECENT)
    ).all()
    events = db.execute(
        select(
            IssueEvent.id,
            IssueEvent.kind,
            IssueEvent.field,
            IssueEvent.created_at,
            Issue.number,
            Issue.title,
            Project.key,
            User.display_name,
        )
        .join(Issue, Issue.id == IssueEvent.issue_id)
        .join(Project, Project.id == Issue.project_id)
        .outerjoin(User, User.id == IssueEvent.actor_id)
        .where(IssueEvent.id.in_(recent_ids))
        .order_by(IssueEvent.created_at.desc())
    ).all()

    projects = list_projects(db, actor, False)
    projects.sort(key=lambda p: (-p["open_issues"], p["name"].lower()))
    return {
        "today": today,
        "counts": {
            "open": count(mine),
            "overdue": count(overdue_query),
            "due_this_week": count(week_query),
            "projects": len(projects),
            "pending_approvals": pending,
        },
        "my_tasks": issues_out(db, tasks),
        "projects": projects[:8],
        "week": {
            "start": monday,
            "days": [{"date": day, "hours": round(logged.get(day, 0.0), 2)} for day in days],
            "total": round(sum(logged.values()), 2),
        },
        "trends": {
            "weekly": weekly(db, visible, today, settings.tz),
            "by_project": by_project(db, visible, today),
        },
        "upcoming_phases": [
            {
                "id": phase.id,
                "name": phase.name,
                "end_date": phase.end_date,
                "project": {"key": key, "name": name},
            }
            for phase, key, name in phases
        ],
        "recent": [
            {
                "id": event_id,
                "kind": kind,
                "field": field,
                "created_at": created_at,
                "actor": actor_name,
                "issue": {"key": f"{key}-{number}", "title": title},
            }
            for event_id, kind, field, created_at, number, title, key, actor_name in events
        ],
    }
