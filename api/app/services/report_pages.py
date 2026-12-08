"""The Reports area: project status, all projects, and time by person.

Every report is one structure of named tables. The page, the printout and the CSV all read
that structure, so a figure is worked out in one place.

Two kinds of figure, labelled wherever they are shown:
  position  how things stand when the report is made (completion, overdue work, open bugs,
            estimated hours, hours logged to date)
  activity  what happened inside the chosen period (hours logged, tasks created and finished)
Planwise keeps no daily history of progress, so no report rebuilds the state of a past day.

Who sees what:
  project status  any member of the project; the CSV is for its project admins
  all projects    the projects the reader can see; the CSV holds the ones they administer
  time by person  everyone's hours in projects the reader administers, and the reader's own
                  hours in the other projects they can see; the CSV holds administered projects
"""

from __future__ import annotations

import csv
import io
import logging
import time
import uuid
from dataclasses import dataclass
from datetime import date, datetime, timedelta, tzinfo
from datetime import time as clock
from decimal import Decimal
from typing import Any
from zoneinfo import ZoneInfo

from sqlalchemy import and_, func, or_, select
from sqlalchemy.orm import Session, aliased

from app.authz import visible_project_ids
from app.config import Settings
from app.core.errors import AppError
from app.core.session import Actor
from app.models import Issue, Phase, Project, Status, TaskList, TimeLog, User
from app.services.common import counted_time, field_error, local_today, users_by_id, utcnow
from app.services.projects import describe
from app.services.reports import BOM, safe_cell
from app.services.timelogs import _administered, work_time

logger = logging.getLogger("planwise.reports")

DEFAULT_PERIOD_DAYS = 30
MAX_PERIOD_DAYS = 366
OVERDUE_SHOWN = 50

HOURS_DEFINITIONS = [
    "Logged: every hour entered in the period, whatever its approval state.",
    "Approved, Pending and Rejected add up to Logged.",
    "Billable: logged hours marked billable. Billable and approved: the part of those hours "
    "that a project admin has approved.",
    "Hours stay counted when their task is deleted later.",
]


# --- the period -------------------------------------------------------------------------
@dataclass(frozen=True)
class Period:
    """Whole days, both ends included, in the Planwise time zone."""

    start: date
    end: date
    tz: ZoneInfo

    @property
    def starts_at(self) -> datetime:
        return datetime.combine(self.start, clock.min, self.tz)

    @property
    def ends_at(self) -> datetime:
        """The first moment after the period."""
        return datetime.combine(self.end + timedelta(days=1), clock.min, self.tz)

    def holds(self, column: Any) -> Any:
        return and_(column >= self.starts_at, column < self.ends_at)

    def out(self) -> dict[str, Any]:
        return {"start_date": self.start, "end_date": self.end}


def period(settings: Settings, start: date | None, end: date | None) -> Period:
    """The chosen period; with nothing chosen, the last 30 days up to today."""
    end = end or local_today(settings.tz)
    start = start or end - timedelta(days=DEFAULT_PERIOD_DAYS - 1)
    if end < start:
        raise field_error("end_date", "The end date must be on or after the start date.")
    if (end - start).days >= MAX_PERIOD_DAYS:
        raise field_error("start_date", "Choose a period of one year or less.")
    return Period(start, end, settings.tz)


# --- building blocks --------------------------------------------------------------------
def _num(value: Any) -> float:
    return float(round(Decimal(value or 0), 2))


def _percent(done: int, total: int) -> int:
    return round(100 * done / total) if total else 0


def _h(value: float) -> str:
    """94.0 -> "94 h", 51.4 -> "51.4 h"."""
    return f"{value:.2f}".rstrip("0").rstrip(".") + " h"


def _count(number: int, one: str, many: str | None = None) -> str:
    """1 project, 2 projects."""
    return f"{number} {one if number == 1 else many or one + 's'}"


def _column(key: str, label: str, kind: str = "text") -> dict[str, str]:
    return {"key": key, "label": label, "kind": kind}


def _table(
    table_id: str,
    title: str,
    basis: str,
    columns: list[dict[str, str]],
    rows: list[dict[str, Any]],
    *,
    total: dict[str, Any] | None = None,
    note: str = "",
    empty: str = "",
) -> dict[str, Any]:
    return {
        "id": table_id,
        "title": title,
        "basis": basis,
        "columns": columns,
        "rows": rows,
        "total": total,
        "note": note,
        "empty": empty,
    }


def _figure(label: str, value: Any, kind: str, basis: str, detail: str = "") -> dict[str, Any]:
    return {"label": label, "value": value, "kind": kind, "basis": basis, "detail": detail}


_HOURS = ("logged", "approved", "pending", "rejected", "billable", "billable_approved")
_HOURS_COLUMNS = [
    _column("logged", "Logged", "hours"),
    _column("approved", "Approved", "hours"),
    _column("pending", "Pending", "hours"),
    _column("rejected", "Rejected", "hours"),
    _column("billable", "Billable", "hours"),
    _column("billable_approved", "Billable and approved", "hours"),
]


def _hours_sums() -> list[Any]:
    """Six sums over time_logs, in the order of _HOURS. Summed as numbers in the database."""
    total = func.sum(TimeLog.hours)
    approved = TimeLog.approval == "approved"
    counted = counted_time()
    return [
        # "Logged" leaves rejected time out; it has its own column (B-02).
        func.coalesce(total.filter(counted), 0),
        func.coalesce(total.filter(approved), 0),
        func.coalesce(total.filter(TimeLog.approval == "pending"), 0),
        func.coalesce(total.filter(TimeLog.approval == "rejected"), 0),
        func.coalesce(total.filter(TimeLog.is_billable, counted), 0),
        func.coalesce(total.filter(TimeLog.is_billable, approved), 0),
    ]


def _hours_row(values: Any) -> dict[str, float]:
    return {name: _num(value) for name, value in zip(_HOURS, values, strict=True)}


def _add_hours(rows: list[dict[str, Any]]) -> dict[str, float]:
    return {name: round(sum(row[name] for row in rows), 2) for name in _HOURS}


def _person(user: User | None) -> str:
    if user is None:
        return "Someone"
    return user.display_name if user.is_active else f"{user.display_name} (deactivated)"


def _in_period(period_: Period) -> Any:
    return and_(TimeLog.log_date >= period_.start, TimeLog.log_date <= period_.end)


def _leaf_and_estimate() -> tuple[Any, Any]:
    """Two filters on Issue. A leaf has no live sub-task: progress counts leaves. A task's own
    estimate counts unless one of its live sub-tasks carries an estimate."""
    child = aliased(Issue)
    is_leaf = ~(
        select(child.id)
        .where(child.parent_task_id == Issue.id, child.deleted_at.is_(None))
        .exists()
    )
    other = aliased(Issue)
    own_estimate = ~(
        select(other.id)
        .where(
            other.parent_task_id == Issue.id,
            other.deleted_at.is_(None),
            other.estimate_hours > 0,
        )
        .exists()
    )
    return is_leaf, own_estimate


def _finish(
    report: dict[str, Any],
    actor: Actor,
    settings: Settings,
    period_: Period,
    db: Session,
    started: float,
    projects: int,
) -> dict[str, Any]:
    user = db.get(User, actor.user_id)
    report.update(
        generated_at=utcnow(),
        generated_by=user.display_name if user else "",
        timezone=settings.planwise_tz,
        period=period_.out(),
    )
    logger.info(
        "report built",
        extra={
            "report": report["report"],
            "projects": projects,
            "start_date": str(period_.start),
            "end_date": str(period_.end),
            "rows": sum(len(table["rows"]) for table in report["tables"]),
            "ms": round((time.perf_counter() - started) * 1000),
        },
    )
    return report


# --- project status ---------------------------------------------------------------------
def project_status(
    db: Session,
    actor: Actor,
    settings: Settings,
    project: Project,
    role: str | None,
    start: date | None,
    end: date | None,
) -> dict[str, Any]:
    started = time.perf_counter()
    period_ = period(settings, start, end)
    today = local_today(settings.tz)
    live = and_(Issue.project_id == project.id, Issue.deleted_at.is_(None))
    status_join = and_(Status.id == Issue.status_id, Status.project_id == Issue.project_id)
    is_leaf, own_estimate = _leaf_and_estimate()

    # Position: tasks and estimates per phase. Tasks in a list outside any phase, or in no
    # list at all, come back under phase None.
    tasks_by_phase: dict[uuid.UUID | None, tuple[int, int, Decimal, int]] = {}
    for phase_id, leaves, done, estimate, no_estimate in db.execute(
        select(
            TaskList.phase_id,
            func.count().filter(is_leaf),
            func.count().filter(is_leaf, Status.category == "done"),
            func.coalesce(func.sum(Issue.estimate_hours).filter(own_estimate), 0),
            func.count().filter(is_leaf, Issue.estimate_hours.is_(None)),
        )
        .select_from(Issue)
        .join(Status, status_join)
        .outerjoin(TaskList, TaskList.id == Issue.task_list_id)
        .where(live)
        .group_by(TaskList.phase_id)
    ):
        tasks_by_phase[phase_id] = (leaves, done, estimate, no_estimate)
    logged_by_phase: dict[uuid.UUID | None, Decimal] = dict(
        db.execute(
            select(TaskList.phase_id, func.sum(TimeLog.hours))
            .select_from(TimeLog)
            .join(Issue, Issue.id == TimeLog.issue_id)
            .outerjoin(TaskList, TaskList.id == Issue.task_list_id)
            .where(TimeLog.project_id == project.id, counted_time())
            .group_by(TaskList.phase_id)
        ).all()
    )
    phases = db.scalars(
        select(Phase).where(Phase.project_id == project.id).order_by(Phase.position, Phase.name)
    ).all()
    owners = users_by_id(db, {phase.owner_id for phase in phases})

    def phase_row(name: str, phase_id: uuid.UUID | None, **extra: Any) -> dict[str, Any]:
        leaves, done, estimate, _none = tasks_by_phase.get(phase_id, (0, 0, Decimal(0), 0))
        return {
            "phase": name,
            "owner": "",
            "start_date": None,
            "end_date": None,
            "done": done,
            "tasks": leaves,
            "percent": _percent(done, leaves),
            "estimated": _num(estimate),
            "logged": _num(logged_by_phase.get(phase_id)),
            **extra,
        }

    phase_rows = [
        phase_row(
            phase.name,
            phase.id,
            owner=_person(owners[phase.owner_id]) if phase.owner_id in owners else "",
            start_date=phase.start_date,
            end_date=phase.end_date,
        )
        for phase in phases
    ]
    if None in tasks_by_phase or None in logged_by_phase:
        phase_rows.append(phase_row("Outside any phase", None))
    tasks = sum(row["tasks"] for row in phase_rows)
    done = sum(row["done"] for row in phase_rows)
    estimated = round(sum(row["estimated"] for row in phase_rows), 2)
    logged_to_date = round(sum(row["logged"] for row in phase_rows), 2)
    no_estimate = sum(values[3] for values in tasks_by_phase.values())

    # Position: overdue work.
    not_done = and_(live, Status.category != "done")
    overdue_where = and_(not_done, Issue.due_date < today)
    overdue_count = (
        db.scalar(
            select(func.count()).select_from(Issue).join(Status, status_join).where(overdue_where)
        )
        or 0
    )
    overdue_rows = [
        {
            "key": f"{project.key}-{number}",
            "title": title,
            "assignee": name or "Unassigned",
            "status": status_name,
            "due_date": due,
            "days_late": (today - due).days,
        }
        for number, title, name, status_name, due in db.execute(
            select(Issue.number, Issue.title, User.display_name, Status.name, Issue.due_date)
            .select_from(Issue)
            .join(Status, status_join)
            .outerjoin(User, User.id == Issue.assignee_id)
            .where(overdue_where)
            .order_by(Issue.due_date, Issue.number)
            .limit(OVERDUE_SHOWN)
        )
    ]

    # Bugs (position and activity) and tasks created and finished (activity), in one pass.
    is_bug = Issue.type == "bug"
    finished = and_(Status.category == "done", period_.holds(Issue.resolved_at))
    counts = db.execute(
        select(
            func.count().filter(is_bug, Status.category != "done"),
            func.count().filter(is_bug, Status.category != "done", Issue.priority <= 2),
            func.count().filter(is_bug, period_.holds(Issue.created_at)),
            func.count().filter(is_bug, finished),
            func.count().filter(period_.holds(Issue.created_at)),
            func.count().filter(finished),
        )
        .select_from(Issue)
        .join(Status, status_join)
        .where(live)
    ).one()
    open_bugs, urgent_bugs, bugs_opened, bugs_fixed, created, finished_count = counts

    # Activity: hours logged in the period, per person.
    people_hours = db.execute(
        select(TimeLog.user_id, *_hours_sums())
        .where(TimeLog.project_id == project.id, _in_period(period_))
        .group_by(TimeLog.user_id)
    ).all()
    users = users_by_id(db, {row[0] for row in people_hours})
    hours_rows = sorted(
        ({"person": _person(users.get(row[0])), **_hours_row(row[1:])} for row in people_hours),
        key=lambda row: (-row["logged"], row["person"].lower()),
    )
    hours_total = _add_hours(hours_rows)

    report = {
        "report": "project_status",
        "title": f"Project status: {project.name}",
        "project": {"key": project.key, "name": project.name},
        "scope": f"{project.key} · {project.name}",
        "can_export": role == "admin",
        "summary": [
            _figure(
                "Complete",
                _percent(done, tasks),
                "percent",
                "position",
                f"{done} of {tasks} tasks done",
            ),
            _figure("Overdue tasks", overdue_count, "number", "position"),
            _figure("Open bugs", open_bugs, "number", "position", f"{urgent_bugs} high priority"),
            _figure(
                "Estimated hours",
                estimated,
                "hours",
                "position",
                f"{_count(no_estimate, 'task')} with no estimate",
            ),
            _figure("Hours logged to date", logged_to_date, "hours", "position"),
            _figure(
                "Hours logged",
                hours_total["logged"],
                "hours",
                "activity",
                f"{_h(hours_total['approved'])} approved, {_h(hours_total['pending'])} pending",
            ),
            _figure("Tasks created", created, "number", "activity"),
            _figure("Tasks finished", finished_count, "number", "activity"),
            _figure("Bugs opened", bugs_opened, "number", "activity"),
            _figure("Bugs fixed", bugs_fixed, "number", "activity"),
        ],
        "tables": [
            _table(
                "phases",
                "Phases",
                "position",
                [
                    _column("phase", "Phase"),
                    _column("owner", "Owner"),
                    _column("start_date", "Start", "date"),
                    _column("end_date", "End", "date"),
                    _column("done", "Done", "number"),
                    _column("tasks", "Tasks", "number"),
                    _column("percent", "Complete", "percent"),
                    _column("estimated", "Estimated", "hours"),
                    _column("logged", "Logged to date", "hours"),
                ],
                phase_rows,
                total={
                    "phase": "Whole project",
                    "done": done,
                    "tasks": tasks,
                    "percent": _percent(done, tasks),
                    "estimated": estimated,
                    "logged": logged_to_date,
                },
                empty="This project has no tasks yet.",
            ),
            _table(
                "overdue",
                "Overdue tasks",
                "position",
                [
                    _column("key", "Key", "issue"),
                    _column("title", "Task"),
                    _column("assignee", "Assigned to"),
                    _column("status", "Status"),
                    _column("due_date", "Due", "date"),
                    _column("days_late", "Days late", "number"),
                ],
                overdue_rows,
                note=(
                    f"The {OVERDUE_SHOWN} most overdue of {overdue_count}."
                    if overdue_count > len(overdue_rows)
                    else ""
                ),
                empty="Nothing is overdue.",
            ),
            _table(
                "hours",
                "Hours by person",
                "activity",
                [_column("person", "Person"), *_HOURS_COLUMNS],
                hours_rows,
                total={"person": "Total", **hours_total} if hours_rows else None,
                empty="No hours were logged in this period.",
            ),
        ],
        "definitions": [
            "Complete: finished tasks out of all tasks, where a task with sub-tasks is counted "
            "through its sub-tasks. Bugs and other item types count as tasks.",
            "Overdue: not finished and due before today.",
            "Estimated: the sum of task estimates. A task's own estimate is left out when its "
            "sub-tasks carry estimates. Tasks with no estimate add nothing.",
            "Tasks finished and bugs fixed: items that are finished now and were finished "
            "inside the period. An item reopened since then is not counted.",
            *HOURS_DEFINITIONS,
        ],
    }
    return _finish(report, actor, settings, period_, db, started, 1)


# --- all projects -----------------------------------------------------------------------
def all_projects(
    db: Session,
    actor: Actor,
    settings: Settings,
    start: date | None,
    end: date | None,
    *,
    administered_only: bool = False,
) -> dict[str, Any]:
    started = time.perf_counter()
    period_ = period(settings, start, end)
    today = local_today(settings.tz)
    administered = set(db.scalars(_administered(actor)))
    wanted = _administered(actor) if administered_only else visible_project_ids(actor)
    projects = db.scalars(
        select(Project)
        .where(Project.id.in_(wanted), Project.is_archived.is_(False))
        .order_by(func.lower(Project.name))
    ).all()
    ids = [project.id for project in projects]
    described = describe(db, projects)
    status_join = and_(Status.id == Issue.status_id, Status.project_id == Issue.project_id)
    _is_leaf, own_estimate = _leaf_and_estimate()

    issue_counts: dict[uuid.UUID, tuple[int, int, Decimal]] = {}
    logged: dict[uuid.UUID, Decimal] = {}
    in_period: dict[uuid.UUID, tuple[Decimal, Decimal]] = {}
    if ids:
        open_ = Status.category != "done"
        for project_id, overdue, bugs, estimate in db.execute(
            select(
                Issue.project_id,
                func.count().filter(open_, Issue.due_date < today),
                func.count().filter(open_, Issue.type == "bug"),
                func.coalesce(func.sum(Issue.estimate_hours).filter(own_estimate), 0),
            )
            .select_from(Issue)
            .join(Status, status_join)
            .where(Issue.project_id.in_(ids), Issue.deleted_at.is_(None))
            .group_by(Issue.project_id)
        ):
            issue_counts[project_id] = (overdue, bugs, estimate)
        logged = dict(
            db.execute(
                select(TimeLog.project_id, func.sum(TimeLog.hours))
                .where(TimeLog.project_id.in_(ids), counted_time())
                .group_by(TimeLog.project_id)
            ).all()
        )
        sums = _hours_sums()
        for project_id, hours, approved in db.execute(
            select(TimeLog.project_id, sums[0], sums[1])
            .where(TimeLog.project_id.in_(ids), _in_period(period_))
            .group_by(TimeLog.project_id)
        ):
            in_period[project_id] = (hours, approved)

    rows = []
    for project in projects:
        extra = described[project.id]
        overdue, bugs, estimate = issue_counts.get(project.id, (0, 0, Decimal(0)))
        hours, approved = in_period.get(project.id, (Decimal(0), Decimal(0)))
        rows.append(
            {
                "key": project.key,
                "project": project.name,
                "group": extra["group"]["name"] if extra["group"] else "",
                "owner": extra["owner"]["display_name"] if extra["owner"] else "",
                "start_date": project.start_date,
                "end_date": project.end_date,
                "done": extra["done_count"],
                "tasks": extra["task_count"],
                "percent": extra["percent_complete"],
                "overdue": overdue,
                "open_bugs": bugs,
                "estimated": _num(estimate),
                "logged": _num(logged.get(project.id)),
                "period_hours": _num(hours),
                "period_approved": _num(approved),
            }
        )

    def add(name: str) -> Any:
        return round(sum(row[name] for row in rows), 2)

    total_tasks, total_done = add("tasks"), add("done")
    count = len(rows)
    scope = (
        f"{_count(count, 'project')} you administer. Archived projects are left out."
        if administered_only
        else f"{_count(count, 'project')} you can see. Archived projects are left out."
    )
    report = {
        "report": "all_projects",
        "title": "All projects",
        "scope": scope,
        "can_export": bool(administered),
        "summary": [
            _figure("Projects", count, "number", "position"),
            _figure(
                "Complete",
                _percent(total_done, total_tasks),
                "percent",
                "position",
                f"{total_done} of {total_tasks} tasks done",
            ),
            _figure("Overdue tasks", add("overdue"), "number", "position"),
            _figure("Open bugs", add("open_bugs"), "number", "position"),
            _figure(
                "Hours logged",
                add("period_hours"),
                "hours",
                "activity",
                f"{_h(add('period_approved'))} approved",
            ),
        ],
        "tables": [
            _table(
                "projects",
                "Projects",
                "position",
                [
                    _column("key", "Key", "project"),
                    _column("project", "Project"),
                    _column("group", "Group"),
                    _column("owner", "Owner"),
                    _column("start_date", "Start", "date"),
                    _column("end_date", "End", "date"),
                    _column("done", "Done", "number"),
                    _column("tasks", "Tasks", "number"),
                    _column("percent", "Complete", "percent"),
                    _column("overdue", "Overdue", "number"),
                    _column("open_bugs", "Open bugs", "number"),
                    _column("estimated", "Estimated", "hours"),
                    _column("logged", "Logged to date", "hours"),
                    _column("period_hours", "Logged in period", "hours"),
                    _column("period_approved", "Approved in period", "hours"),
                ],
                rows,
                total={
                    "key": "",
                    "project": f"Total, {_count(count, 'project')}",
                    "done": total_done,
                    "tasks": total_tasks,
                    "percent": _percent(total_done, total_tasks),
                    "overdue": add("overdue"),
                    "open_bugs": add("open_bugs"),
                    "estimated": add("estimated"),
                    "logged": add("logged"),
                    "period_hours": add("period_hours"),
                    "period_approved": add("period_approved"),
                }
                if rows
                else None,
                note="Logged in period and Approved in period follow the chosen period. "
                "Every other column shows the position now.",
                empty="There are no projects to show.",
            )
        ],
        "definitions": [
            "The totals cover only the projects listed here, not the whole organisation.",
            "Complete: finished tasks out of all tasks, where a task with sub-tasks is counted "
            "through its sub-tasks.",
            "Overdue: not finished and due before today. Open bugs: bugs that are not finished.",
            "Estimated: the sum of task estimates; tasks with no estimate add nothing.",
            "Hours stay counted when their task is deleted later.",
        ],
    }
    return _finish(report, actor, settings, period_, db, started, count)


# --- time by person ---------------------------------------------------------------------
def time_by_person(
    db: Session,
    actor: Actor,
    settings: Settings,
    start: date | None,
    end: date | None,
    *,
    project_key: str | None = None,
    person: uuid.UUID | None = None,
    administered_only: bool = False,
) -> dict[str, Any]:
    started = time.perf_counter()
    period_ = period(settings, start, end)
    administered = _administered(actor)
    administered_count = db.scalar(select(func.count()).select_from(administered.subquery())) or 0
    in_administered = TimeLog.project_id.in_(administered)
    own = and_(TimeLog.user_id == actor.user_id, TimeLog.project_id.in_(visible_project_ids(actor)))
    whose = in_administered if administered_only else or_(in_administered, own)
    where = [_in_period(period_), whose]
    chosen: Project | None = None
    if project_key:
        chosen = db.scalar(
            select(Project).where(
                Project.key == project_key.strip().upper(),
                Project.id.in_(visible_project_ids(actor)),
            )
        )
        if chosen is None:
            raise AppError("not_found")
        where.append(TimeLog.project_id == chosen.id)
    chosen_person: User | None = None
    if person is not None:
        chosen_person = db.get(User, person)
        if chosen_person is None:
            raise AppError("not_found")
        where.append(TimeLog.user_id == person)

    found = db.execute(
        select(TimeLog.user_id, TimeLog.project_id, *_hours_sums())
        .where(*where)
        .group_by(TimeLog.user_id, TimeLog.project_id)
    ).all()
    users = users_by_id(db, {row[0] for row in found})
    project_ids = {row[1] for row in found}
    projects = (
        {p.id: p for p in db.scalars(select(Project).where(Project.id.in_(project_ids)))}
        if project_ids
        else {}
    )
    detail = sorted(
        (
            {
                "person": _person(users.get(user_id)),
                "key": projects[project_id].key,
                "project": projects[project_id].name,
                "_user": user_id,
                **_hours_row(values),
            }
            for user_id, project_id, *values in found
        ),
        key=lambda row: (row["person"].lower(), row["key"]),
    )
    by_person: dict[uuid.UUID, list[dict[str, Any]]] = {}
    for row in detail:
        by_person.setdefault(row.pop("_user"), []).append(row)
    people = sorted(
        (
            {"person": rows[0]["person"], "projects": len(rows), **_add_hours(rows)}
            for rows in by_person.values()
        ),
        key=lambda row: (-row["logged"], row["person"].lower()),
    )
    total = _add_hours(detail)

    if actor.is_admin:
        scope = "Everyone's hours in every project."
    elif administered_only:
        scope = f"Everyone's hours in the {_count(administered_count, 'project')} you administer."
    elif administered_count:
        scope = (
            f"Everyone's hours in the {_count(administered_count, 'project')} you administer, "
            "and your own hours in the other projects you can see."
        )
    else:
        scope = "Your own hours. Project admins see everyone's hours for their projects."
    if chosen is not None:
        scope = f"{chosen.key} · {chosen.name}. {scope}"
    if chosen_person is not None:
        scope = f"{chosen_person.display_name} only. {scope}"
    entries, more = _time_entries(db, where, settings.tz)

    report = {
        "report": "time_by_person",
        "title": "Time by person",
        "project": {"key": chosen.key, "name": chosen.name} if chosen else None,
        "scope": scope,
        "can_export": bool(administered_count),
        "summary": [
            _figure(
                "Hours logged",
                total["logged"],
                "hours",
                "activity",
                _count(len(people), "person", "people"),
            ),
            _figure("Approved", total["approved"], "hours", "activity"),
            _figure("Pending approval", total["pending"], "hours", "activity"),
            _figure("Rejected", total["rejected"], "hours", "activity"),
            _figure(
                "Billable",
                total["billable"],
                "hours",
                "activity",
                f"{_h(total['billable_approved'])} approved",
            ),
        ],
        "tables": [
            _table(
                "people",
                "By person",
                "activity",
                [
                    _column("person", "Person"),
                    _column("projects", "Projects", "number"),
                    *_HOURS_COLUMNS,
                ],
                people,
                total={"person": "Total", **total} if people else None,
                empty="No hours were logged in this period.",
            ),
            _table(
                "detail",
                "By person and project",
                "activity",
                [
                    _column("person", "Person"),
                    _column("key", "Key", "project"),
                    _column("project", "Project"),
                    *_HOURS_COLUMNS,
                ],
                detail,
                total={"person": "Total", **total} if detail else None,
                empty="No hours were logged in this period.",
            ),
            _table(
                "entries",
                "Time entries: who worked on what, and when",
                "activity",
                [
                    _column("log_date", "Date", "date"),
                    _column("work_time", "Time", "time"),
                    _column("person", "Person"),
                    _column("project", "Project"),
                    _column("key", "Key", "issue"),
                    _column("task", "Task"),
                    _column("hours", "Hours", "hours"),
                    _column("billable", "Billable"),
                    _column("approval", "Approval"),
                    _column("note", "Note"),
                    _column("logged_at", "Entered at", "time"),
                ],
                entries,
                note=(
                    f"Showing the latest {ENTRY_LIMIT:,} entries. Choose a shorter period, a "
                    "project or a person to see the rest."
                    if more
                    else "Time: when on the day the work was done, as the person entered it. "
                    "Entered at: when they logged it in Planwise. Rejected entries are listed "
                    "but not counted in the hours above."
                ),
                empty="No hours were logged in this period.",
            ),
        ],
        "definitions": [
            "A person's total covers only the projects named in the line under the title.",
            *HOURS_DEFINITIONS,
            "Planwise records hours, not rates, so this report shows no money.",
        ],
    }
    return _finish(report, actor, settings, period_, db, started, len(project_ids))


ENTRY_LIMIT = 2000
_APPROVAL_LABEL = {"approved": "Approved", "pending": "Pending", "rejected": "Rejected"}


def _entered(when: datetime) -> str:
    return f"{when.day} {when:%b %Y, %H:%M}"


def _time_entries(db: Session, where: list[Any], tz: tzinfo) -> tuple[list[dict[str, Any]], bool]:
    """One row per time entry, newest first: the day and time of the work, who, which project
    and task, how long, the entry's note, and when it was entered."""
    rows = db.execute(
        select(TimeLog, Issue.number, Issue.title, Project.key, Project.name, User.display_name)
        .join(Issue, Issue.id == TimeLog.issue_id)
        .join(Project, Project.id == TimeLog.project_id)
        .join(User, User.id == TimeLog.user_id)
        .where(*where)
        .order_by(
            TimeLog.log_date.desc(),
            TimeLog.start_time.desc().nulls_last(),
            TimeLog.created_at.desc(),
        )
        .limit(ENTRY_LIMIT + 1)
    ).all()
    entries = [
        {
            "log_date": log.log_date.isoformat(),
            "work_time": work_time(log),
            "person": name,
            "project": project_name,
            "key": f"{key}-{number}",
            "task": title,
            "hours": _num(log.hours),
            "billable": "Yes" if log.is_billable else "No",
            "approval": _APPROVAL_LABEL.get(log.approval, log.approval),
            "note": log.note,
            "logged_at": _entered(log.created_at.astimezone(tz)),
        }
        for log, number, title, key, project_name, name in rows[:ENTRY_LIMIT]
    ]
    return entries, len(rows) > ENTRY_LIMIT


# --- CSV --------------------------------------------------------------------------------
def to_csv(report: dict[str, Any]) -> str:
    """The whole report as one CSV file: a heading, then each table under its own title.
    No report writes a negative number, so the formula guard never changes a figure."""
    buffer = io.StringIO()
    writer = csv.writer(buffer)

    def line(*cells: Any) -> None:
        writer.writerow([safe_cell(cell) for cell in cells])

    span = report["period"]
    line(report["title"])
    line("Period", span["start_date"], span["end_date"])
    line("Generated", f"{report['generated_at']:%Y-%m-%d %H:%M} UTC", report["generated_by"])
    line("Covers", report["scope"])
    line()
    line("Summary", "Value", "Basis", "Note")
    for figure in report["summary"]:
        line(figure["label"], figure["value"], _basis(figure["basis"]), figure["detail"])
    for table in report["tables"]:
        line()
        line(table["title"], _basis(table["basis"]))
        line(*(column["label"] for column in table["columns"]))
        for row in [*table["rows"], *([table["total"]] if table["total"] else [])]:
            line(*(row.get(column["key"]) for column in table["columns"]))
    return BOM + buffer.getvalue()


def _basis(basis: str) -> str:
    return "As of now" if basis == "position" else "In the period"


def csv_name(report: dict[str, Any]) -> str:
    span = report["period"]
    name = report["report"].replace("_", "-")
    if report.get("project"):
        name += "-" + report["project"]["key"].lower()
    return f"planwise-{name}-{span['start_date']}-to-{span['end_date']}.csv"
