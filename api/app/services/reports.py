"""Project dashboard, CSV export and the admin adoption panel (architecture.md 1, 4.1).

CSV export is streamed, starts with a UTF-8 BOM (so Excel reads Devanagari), and is
injection-safe: a cell starting with = + - @ tab or carriage return gets a leading quote.
"""

from __future__ import annotations

import csv
import io
import uuid
from collections.abc import Iterator
from datetime import UTC, date, timedelta, tzinfo
from typing import Any

from sqlalchemy import and_, func, select
from sqlalchemy.orm import Session

from app.db import Database
from app.models import (
    Issue,
    IssueLabel,
    Label,
    Phase,
    Project,
    ProjectMember,
    Sprint,
    Status,
    TaskList,
    TimeLog,
    User,
    UserActivityDay,
)
from app.services.common import counted_time, utcnow
from app.services.issues import issues_out
from app.templates import FEEDBACK_PROJECT

CSV_COLUMNS = (
    "key", "project", "type", "title", "status", "status_category", "priority", "assignee",
    "reporter", "labels", "due_date", "story_points", "epic", "sprint", "created_at",
    "updated_at", "resolved_at", "description", "start_date", "estimate_hours", "logged_hours",
    "phase", "task_list", "parent_task",
)  # fmt: skip
PRIORITY = {1: "Highest", 2: "High", 3: "Medium", 4: "Low", 5: "Lowest"}
_FORMULA_START = ("=", "+", "-", "@", "\t", "\r")
BOM = "\ufeff"  # so Excel reads the file as UTF-8


def safe_cell(value: Any) -> str:
    text = "" if value is None else str(value)
    return "'" + text if text.startswith(_FORMULA_START) else text


def project_stats(db: Session, project: Project, today: date, tz: tzinfo = UTC) -> dict[str, Any]:
    open_where = and_(Issue.project_id == project.id, Issue.deleted_at.is_(None))
    by_status = [
        {"id": s.id, "name": s.name, "category": s.category, "count": count}
        for s, count in db.execute(
            select(Status, func.count(Issue.id))
            .outerjoin(Issue, and_(Issue.status_id == Status.id, Issue.deleted_at.is_(None)))
            .where(Status.project_id == project.id)
            .group_by(Status.id)
            .order_by(Status.position)
        )
    ]
    not_done = and_(open_where, Status.category != "done")
    joined = select(Issue).join(
        Status, and_(Status.id == Issue.status_id, Status.project_id == Issue.project_id)
    )
    by_assignee = [
        {"user": {"id": uid, "display_name": name} if uid else None, "count": count}
        for uid, name, count in db.execute(
            select(Issue.assignee_id, User.display_name, func.count())
            .select_from(Issue)
            .join(Status, and_(Status.id == Issue.status_id, Status.project_id == Issue.project_id))
            .outerjoin(User, User.id == Issue.assignee_id)
            .where(not_done)
            .group_by(Issue.assignee_id, User.display_name)
            .order_by(func.count().desc())
        )
    ]
    overdue = db.scalars(
        joined.where(not_done, Issue.due_date < today).order_by(Issue.due_date).limit(20)
    ).all()
    week_ago = utcnow() - timedelta(days=7)
    created = db.scalar(select(func.count()).where(open_where, Issue.created_at >= week_ago))
    closed = db.scalar(select(func.count()).where(open_where, Issue.resolved_at >= week_ago))
    from app.services.planning import outline
    from app.services.timelogs import hours_by_person
    from app.services.trends import weekly

    plan = outline(db, project)
    return {
        "by_status": by_status,
        "by_assignee": by_assignee,
        "overdue": issues_out(db, overdue),
        "open": sum(row["count"] for row in by_assignee),
        "created_last_7_days": created or 0,
        "closed_last_7_days": closed or 0,
        "rollup": plan["project"]["rollup"],
        "phases": [
            {
                "id": phase["id"],
                "name": phase["name"],
                "owner": phase["owner"],
                "start_date": phase["start_date"] or phase["rollup"]["start_date"],
                "end_date": phase["end_date"] or phase["rollup"]["end_date"],
                **{
                    name: phase["rollup"][name]
                    for name in (
                        "task_count",
                        "done_count",
                        "percent_complete",
                        "estimate_hours",
                        "logged_hours",
                    )
                },
            }
            for phase in plan["phases"]
        ],
        "hours_by_person": hours_by_person(db, project),
        "weekly": weekly(db, [project.id], today, tz),
    }


def export_rows(database: Database, project_id: uuid.UUID | None) -> Iterator[str]:
    """CSV text, one chunk at a time, read in its own short transaction."""
    buffer = io.StringIO()
    writer = csv.writer(buffer)
    yield BOM
    writer.writerow(CSV_COLUMNS)
    with database.session() as db:
        labels: dict[uuid.UUID, list[str]] = {}
        for issue_id, name in db.execute(
            select(IssueLabel.issue_id, Label.name).join(Label, Label.id == IssueLabel.label_id)
        ):
            labels.setdefault(issue_id, []).append(name)
        names = dict(db.execute(select(User.id, User.display_name)).all())
        statuses = {s.id: s for s in db.scalars(select(Status))}
        sprints = dict(db.execute(select(Sprint.id, Sprint.name)).all())
        projects = {p.id: p for p in db.scalars(select(Project))}
        epics = {i.id: i for i in db.scalars(select(Issue).where(Issue.type == "epic"))}
        phases = dict(db.execute(select(Phase.id, Phase.name)).all())
        task_lists = {t.id: t for t in db.scalars(select(TaskList))}
        logged = dict(
            db.execute(
                select(TimeLog.issue_id, func.sum(TimeLog.hours))
                .where(counted_time())
                .group_by(TimeLog.issue_id)
            ).all()
        )
        numbers = dict(
            db.execute(
                select(Issue.id, Issue.number).where(
                    Issue.id.in_(
                        select(Issue.parent_task_id).where(Issue.parent_task_id.is_not(None))
                    )
                )
            ).all()
        )
        query = (
            select(Issue).where(Issue.deleted_at.is_(None)).order_by(Issue.project_id, Issue.number)
        )
        if project_id is not None:
            query = query.where(Issue.project_id == project_id)
        for issue in db.scalars(query.execution_options(yield_per=500)):
            project = projects[issue.project_id]
            status = statuses[issue.status_id]
            epic = epics.get(issue.parent_id) if issue.parent_id else None
            task_list = task_lists.get(issue.task_list_id) if issue.task_list_id else None
            parent_number = numbers.get(issue.parent_task_id) if issue.parent_task_id else None
            writer.writerow(
                safe_cell(v)
                for v in (
                    f"{project.key}-{issue.number}",
                    project.name,
                    issue.type,
                    issue.title,
                    status.name,
                    status.category,
                    PRIORITY.get(issue.priority, issue.priority),
                    names.get(issue.assignee_id, ""),
                    names.get(issue.reporter_id, ""),
                    ", ".join(sorted(labels.get(issue.id, []))),
                    issue.due_date,
                    issue.story_points,
                    f"{project.key}-{epic.number}" if epic else "",
                    sprints.get(issue.sprint_id, ""),
                    issue.created_at.isoformat(),
                    issue.updated_at.isoformat(),
                    issue.resolved_at.isoformat() if issue.resolved_at else "",
                    issue.description_md,
                    issue.start_date,
                    issue.estimate_hours,
                    logged.get(issue.id, ""),
                    phases.get(task_list.phase_id, "") if task_list else "",
                    task_list.name if task_list else "",
                    f"{project.key}-{parent_number}" if parent_number else "",
                )
            )
            if buffer.tell() > 64 * 1024:
                yield buffer.getvalue()
                buffer.seek(0)
                buffer.truncate()
    yield buffer.getvalue()


def adoption(db: Session) -> dict[str, Any]:
    """Per team (project): weekly active share, items created and closed per week (M1)."""
    now = utcnow()
    week_ago_day = (now - timedelta(days=7)).date()
    # A fixed handful of questions for all teams together; asked team by team this was ten
    # round trips for each project.
    projects = db.scalars(
        select(Project).where(Project.is_archived.is_(False)).order_by(Project.name)
    ).all()
    members: dict[uuid.UUID, set[uuid.UUID]] = {project.id: set() for project in projects}
    for project_id, user_id in db.execute(
        select(ProjectMember.project_id, ProjectMember.user_id)
        .join(User, User.id == ProjectMember.user_id)
        .where(User.is_active.is_(True))
    ):
        if project_id in members:
            members[project_id].add(user_id)
    seen = set(
        db.scalars(
            select(UserActivityDay.user_id).where(UserActivityDay.day >= week_ago_day).distinct()
        )
    )
    spans = [
        (now - timedelta(days=7 * (back + 1)), now - timedelta(days=7 * back)) for back in range(4)
    ]

    def per_week(moment: Any) -> dict[uuid.UUID, tuple[int, ...]]:
        counts = [func.count().filter(moment >= start, moment < end) for start, end in spans]
        return {
            row[0]: tuple(row[1:])
            for row in db.execute(
                select(Issue.project_id, *counts)
                .where(Issue.deleted_at.is_(None), moment >= spans[-1][0], moment < now)
                .group_by(Issue.project_id)
            )
        }

    created, closed = per_week(Issue.created_at), per_week(Issue.resolved_at)
    nothing = (0, 0, 0, 0)
    rows = []
    for project in projects:
        people = members[project.id]
        active = len(people & seen)
        rows.append(
            {
                "project": {"key": project.key, "name": project.name},
                "members": len(people),
                "active_last_7_days": active,
                "active_share": round(active / len(people), 2) if people else 0.0,
                "weeks": [
                    {
                        "week_ending": end.date(),
                        "created": created.get(project.id, nothing)[back],
                        "closed": closed.get(project.id, nothing)[back],
                    }
                    for back, (_, end) in enumerate(spans)
                ],
            }
        )
    feedback = None
    feed = db.scalar(select(Project).where(Project.key == FEEDBACK_PROJECT))
    if feed is not None:

        def count(template: str, done: bool) -> int:
            query = (
                select(func.count())
                .select_from(Issue)
                .join(
                    Status,
                    and_(Status.id == Issue.status_id, Status.project_id == Issue.project_id),
                )
                .where(
                    Issue.project_id == feed.id,
                    Issue.deleted_at.is_(None),
                    Issue.template_key == template,
                )
            )
            query = (
                query.where(Status.category == "done")
                if done
                else query.where(Status.category != "done")
            )
            return int(db.scalar(query) or 0)

        feedback = {
            "use_cases_closed": count("use_case", True),
            "use_cases_open": count("use_case", False),
            "missing_open": count("missing", False),
        }
    return {"projects": rows, "feedback": feedback}
