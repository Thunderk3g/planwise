"""Support reports (docs/support-operations.md, 5-7): the overview by client, level, status and
desk; the SLA report of targets that crossed their SLA; and the time report that splits logged
hours into support and implementation work."""

from __future__ import annotations

import uuid
from collections.abc import Iterable
from dataclasses import dataclass, field
from datetime import date, datetime, time, timedelta
from decimal import Decimal
from typing import Any

from sqlalchemy import and_, func, literal, or_, select, true, union_all
from sqlalchemy.orm import Session

from app.authz.policy import visible_project_ids
from app.config import Settings
from app.core.session import Actor
from app.models import Client, Issue, Project, Status, Ticket, TimeLog
from app.models.support import LEVELS
from app.services import clients
from app.services.common import counted_time, field_error, user_brief, users_by_id, utcnow
from app.services.ticket_levels import ClientFilter
from app.services.tickets import tickets_out, urgency_order

MAX_TIME_REPORT_DAYS = 92
CLIENT_TICKETS_PER_DESK = 50
CATEGORY_ORDER = {"todo": 0, "in_progress": 1, "done": 2}


def local_day_start(settings: Settings, day: date) -> datetime:
    """The start of a local calendar day (an aware datetime)."""
    return datetime.combine(day, time.min, tzinfo=settings.tz)


def local_date(settings: Settings, at: datetime) -> date:
    return at.astimezone(settings.tz).date()


def check_range(start: date | None, end: date | None) -> None:
    """`to` must not be before `from`."""
    if start is not None and end is not None and end < start:
        raise field_error("to", "Use a date on or after the from date.")


MAX_SLA_ROWS = 1000  # targets in one SLA report answer
SLA_ROWS = 500
MAX_SLA_OFFSET = 1_000_000


def _crossed(due: Any, met: Any, now: datetime) -> Any:
    """SQL for "this target crossed its SLA": met late (missed), or past due and still unmet
    (breached). The same rule as tickets.sla_state."""
    return and_(
        due.is_not(None),
        or_(and_(met.is_not(None), met > due), and_(met.is_(None), due < now)),
    )


@dataclass
class _Tally:
    open: int = 0
    closed: int = 0
    breached: int = 0

    def add(self, open_: int, closed: int, breached: int) -> None:
        self.open += open_
        self.closed += closed
        self.breached += breached

    def out(self) -> dict[str, int]:
        return {"open": self.open, "closed": self.closed, "breached": self.breached}


@dataclass
class _Bucket:
    all: _Tally = field(default_factory=_Tally)
    levels: dict[str, _Tally] = field(default_factory=lambda: {lvl: _Tally() for lvl in LEVELS})


def overview(
    db: Session, settings: Settings, actor: Actor, start: date | None, end: date | None
) -> dict[str, Any]:
    """The tickets are counted in the database, one row per desk, client, level and status:
    a few hundred rows at most, however many tickets there are."""
    now = utcnow()
    is_open = Issue.resolved_at.is_(None)
    query = (
        select(
            Ticket.project_id,
            Ticket.client_id,
            Ticket.level,
            Status.name,
            Status.category,
            func.count().filter(is_open),
            func.count().filter(~is_open),
            func.count().filter(
                or_(
                    _crossed(Ticket.first_response_due_at, Ticket.first_responded_at, now),
                    _crossed(Ticket.resolution_due_at, Issue.resolved_at, now),
                )
            ),
        )
        .join(Issue, Issue.id == Ticket.issue_id)
        .join(Status, Status.id == Issue.status_id)
        .where(Ticket.project_id.in_(visible_project_ids(actor)), Issue.deleted_at.is_(None))
        .group_by(Ticket.project_id, Ticket.client_id, Ticket.level, Status.name, Status.category)
    )
    if start is not None:
        query = query.where(Ticket.created_at >= local_day_start(settings, start))
    if end is not None:
        query = query.where(Ticket.created_at < local_day_start(settings, end + timedelta(days=1)))
    rows = db.execute(query).all()
    client_rows = clients.by_id(db, [row[1] for row in rows])

    totals = _Tally()
    by_client: dict[uuid.UUID, _Bucket] = {}
    no_client = _Bucket()
    any_without_client = False
    by_status: dict[tuple[str, str], int] = {}
    # Every desk the person can see is listed, even with no tickets yet.
    by_desk: dict[uuid.UUID, tuple[Project, _Tally]] = {
        desk.id: (desk, _Tally())
        for desk in db.scalars(
            select(Project).where(
                Project.id.in_(visible_project_ids(actor)),
                Project.service_desk_enabled.is_(True),
                Project.is_archived.is_(False),
            )
        )
    }
    # A desk that was switched off or archived still shows the tickets it has.
    other_desks = {row[0] for row in rows} - set(by_desk)
    if other_desks:
        for desk in db.scalars(select(Project).where(Project.id.in_(other_desks))):
            by_desk[desk.id] = (desk, _Tally())
    for project_id, client_id, level, status_name, category, open_, closed, breached in rows:
        totals.add(open_, closed, breached)
        if client_id is not None:
            bucket = by_client.setdefault(client_id, _Bucket())
        else:
            bucket = no_client
            any_without_client = True
        bucket.all.add(open_, closed, breached)
        if level in bucket.levels:
            bucket.levels[level].add(open_, closed, breached)
        key = (status_name, category)
        by_status[key] = by_status.get(key, 0) + open_ + closed
        by_desk[project_id][1].add(open_, closed, breached)

    entries: list[tuple[Client | None, _Bucket]] = [
        (client_rows.get(client_id), bucket) for client_id, bucket in by_client.items()
    ]
    if any_without_client:
        entries.append((None, no_client))
    entries.sort(
        key=lambda e: (-e[1].all.open, e[0] is None, e[0].name.lower() if e[0] is not None else "")
    )
    return {
        "totals": totals.out(),
        "by_client": [
            {
                "client": clients.brief(client),
                **bucket.all.out(),
                "by_level": {level: tally.out() for level, tally in bucket.levels.items()},
            }
            for client, bucket in entries
        ],
        "by_status": [
            {"category": category, "name": name, "count": count}
            for (name, category), count in sorted(
                by_status.items(),
                key=lambda kv: (CATEGORY_ORDER.get(kv[0][1], 3), kv[0][0].lower()),
            )
        ],
        "by_desk": [
            {"project": {"key": project.key, "name": project.name}, **tally.out()}
            for project, tally in sorted(
                by_desk.values(), key=lambda d: (d[0].name.lower(), d[0].key)
            )
        ],
    }


def desks(db: Session, actor: Actor) -> list[dict[str, Any]]:
    """The service desks the person can see, `[{key, name}]` by name: live projects with the
    help portal on, and any project that has tickets (a desk whose portal was turned off, or
    that was archived, still has them). The same desks as the overview's `by_desk`."""
    with_tickets = (
        select(Ticket.project_id)
        .join(Issue, Issue.id == Ticket.issue_id)
        .where(Issue.deleted_at.is_(None))
    )
    rows = db.scalars(
        select(Project).where(
            Project.id.in_(visible_project_ids(actor)),
            or_(
                and_(Project.service_desk_enabled.is_(True), Project.is_archived.is_(False)),
                Project.id.in_(with_tickets),
            ),
        )
    ).all()
    return [
        {"key": project.key, "name": project.name}
        for project in sorted(rows, key=lambda p: (p.name.lower(), p.key))
    ]


def client_tickets(
    db: Session, actor: Actor, client: ClientFilter, limit: int = CLIENT_TICKETS_PER_DESK
) -> dict[str, Any]:
    """One client's open tickets on every desk the person can see, in one answer: per desk
    the first `limit` in the queue's order, and `more` when the desk has others. Desks
    without an open ticket of the client are left out. The items have the queue's shape."""
    from app.services.issues import issues_out

    place = (
        func.row_number()
        .over(partition_by=Ticket.project_id, order_by=urgency_order())
        .label("place")
    )
    ranked = (
        select(Ticket.issue_id.label("issue_id"), place)
        .join(Issue, Issue.id == Ticket.issue_id)
        .join(Status, Status.id == Issue.status_id)
        .where(
            Ticket.project_id.in_(visible_project_ids(actor)),
            Issue.deleted_at.is_(None),
            Status.category != "done",
            client.condition(Ticket.client_id),
        )
        .subquery()
    )
    rows = db.execute(
        select(Ticket, Issue, Project)
        .join(Issue, Issue.id == Ticket.issue_id)
        .join(Project, Project.id == Ticket.project_id)
        .join(ranked, ranked.c.issue_id == Ticket.issue_id)
        .where(ranked.c.place <= limit + 1)
        .order_by(func.lower(Project.name), Project.key, ranked.c.place)
    ).all()
    shown: list[tuple[Ticket, Issue]] = []
    groups: dict[uuid.UUID, dict[str, Any]] = {}
    for ticket, issue, project in rows:
        group = groups.setdefault(
            project.id,
            {"project": {"key": project.key, "name": project.name}, "items": [], "more": False},
        )
        if len(group["items"]) < limit:
            group["items"].append(issue.id)
            shown.append((ticket, issue))
        else:
            group["more"] = True
    issues = {
        pair[1].id: out
        for pair, out in zip(shown, issues_out(db, [issue for _, issue in shown]), strict=True)
    }
    tickets = tickets_out(db, shown)
    for group in groups.values():
        group["items"] = [
            {"issue": issues[issue_id], "ticket": tickets[issue_id]} for issue_id in group["items"]
        ]
    return {"desks": list(groups.values())}


def sla_report(
    db: Session,
    settings: Settings,
    actor: Actor,
    level: str | None,
    client: ClientFilter | None,
    project_key: str | None,
    start: date | None,
    end: date | None,
    limit: int = SLA_ROWS,
    offset: int = 0,
) -> dict[str, Any]:
    """Every target that crossed its SLA, found, filtered, counted and sorted in the database.

    One answer holds at most `limit` targets, starting at `offset` in the report's order.
    `total` says how many there are; `total` and `summary` always count all of them."""
    now = utcnow()

    def in_range(due: Any) -> Any:
        """`from` and `to` are days in the app's time zone, compared with the due time."""
        conditions = []
        if start is not None:
            conditions.append(due >= local_day_start(settings, start))
        if end is not None:
            conditions.append(due < local_day_start(settings, end + timedelta(days=1)))
        return and_(true(), *conditions)

    # The tickets with at least one such target, read once; each then gives one row per target.
    late = (
        select(
            Ticket.first_response_due_at.label("response_due"),
            Ticket.first_responded_at.label("response_met"),
            Ticket.resolution_due_at.label("resolution_due"),
            Issue.resolved_at.label("resolution_met"),
            Ticket.level.label("level"),
            Ticket.client_id.label("client_id"),
            Ticket.project_id.label("project_id"),
            Issue.number.label("number"),
            Issue.title.label("title"),
            Issue.status_id.label("status_id"),
        )
        .join(Issue, Issue.id == Ticket.issue_id)
        .where(
            Ticket.project_id.in_(visible_project_ids(actor)),
            Issue.deleted_at.is_(None),
            or_(
                and_(
                    _crossed(Ticket.first_response_due_at, Ticket.first_responded_at, now),
                    in_range(Ticket.first_response_due_at),
                ),
                and_(
                    _crossed(Ticket.resolution_due_at, Issue.resolved_at, now),
                    in_range(Ticket.resolution_due_at),
                ),
            ),
        )
    )
    if level is not None:
        late = late.where(Ticket.level == level)
    if client is not None:
        late = late.where(client.condition(Ticket.client_id))
    if project_key:
        late = late.where(
            Ticket.project_id.in_(select(Project.id).where(Project.key == project_key.upper()))
        )
    found = late.cte("late")

    def crossed(target: str, due: Any, met: Any) -> Any:
        return select(
            literal(target).label("target"),
            due.label("due_at"),
            met.label("met_at"),
            found.c.level,
            found.c.client_id,
            found.c.project_id,
            found.c.number,
            found.c.title,
            found.c.status_id,
        ).where(_crossed(due, met, now), in_range(due))

    targets = union_all(
        crossed("first_response", found.c.response_due, found.c.response_met),
        crossed("resolution", found.c.resolution_due, found.c.resolution_met),
    ).subquery("targets")
    per_level = {
        lvl: int(count)
        for lvl, count in db.execute(
            select(targets.c.level, func.count()).group_by(targets.c.level)
        )
    }
    total = sum(per_level.values())
    rows = (
        db.execute(
            select(
                targets.c.target,
                targets.c.due_at,
                targets.c.met_at,
                targets.c.level,
                targets.c.client_id,
                targets.c.number,
                targets.c.title,
                Status.name.label("status_name"),
                Status.category,
                Project.key,
                Project.name.label("project_name"),
            )
            .join(Status, Status.id == targets.c.status_id)
            .join(Project, Project.id == targets.c.project_id)
            # By level, then the most overdue first; the rest only makes the order fixed.
            .order_by(
                targets.c.level,
                (func.coalesce(targets.c.met_at, now) - targets.c.due_at).desc(),
                Project.key,
                targets.c.number,
                targets.c.target,
            )
            .offset(offset)
            .limit(limit)
        ).all()
        if total > offset
        else []
    )
    client_rows = clients.by_id(db, [row.client_id for row in rows])
    items = [
        {
            "issue": {
                "key": f"{row.key}-{row.number}",
                "title": row.title,
                "status": {"name": row.status_name, "category": row.category},
            },
            "project": {"key": row.key, "name": row.project_name},
            "client": clients.brief(client_rows.get(row.client_id) if row.client_id else None),
            "level": row.level,
            "target": row.target,
            "state": "missed" if row.met_at is not None else "breached",
            "due_at": row.due_at,
            "met_at": row.met_at,
            "overdue_hours": round(((row.met_at or now) - row.due_at).total_seconds() / 3600, 1),
        }
        for row in rows
    ]
    return {
        "items": items,
        "summary": {lvl: per_level.get(lvl, 0) for lvl in LEVELS},
        "total": total,
    }


# --- time report ----------------------------------------------------------------------------
def _hours(value: Decimal) -> float:
    return float(round(value, 2))


@dataclass(frozen=True)
class _Log:
    date: date
    user_id: uuid.UUID
    client_id: uuid.UUID | None
    kind: str
    hours: Decimal


def _sum(logs: Iterable[_Log], kind: str | None = None) -> Decimal:
    return sum((log.hours for log in logs if kind is None or log.kind == kind), Decimal(0))


def time_report(
    db: Session,
    actor: Actor,
    start: date,
    end: date,
    user_id: uuid.UUID | None,
    client: ClientFilter | None,
    include_rows: bool = True,
) -> dict[str, Any]:
    """`include_rows=False` leaves out `rows`, the detail the totals are built from: the
    support page shows the totals only."""
    check_range(start, end)
    if (end - start).days > MAX_TIME_REPORT_DAYS:
        raise field_error("to", f"Choose at most {MAX_TIME_REPORT_DAYS} days.")
    # Everyone but a global admin sees only their own time.
    only_user = user_id if actor.is_admin else actor.user_id
    query = (
        select(
            TimeLog.log_date,
            TimeLog.user_id,
            TimeLog.hours,
            Ticket.issue_id,
            Ticket.client_id,
            Project.client_id,
        )
        .join(Issue, Issue.id == TimeLog.issue_id)
        .join(Project, Project.id == TimeLog.project_id)
        .outerjoin(Ticket, Ticket.issue_id == Issue.id)
        .where(
            Issue.deleted_at.is_(None),
            TimeLog.log_date >= start,
            TimeLog.log_date <= end,
            counted_time(),  # hours an admin rejected are not counted, as in every other report
        )
    )
    if only_user is not None:
        query = query.where(TimeLog.user_id == only_user)
    logs = [
        _Log(day, user, ticket_client, "support", hours)
        if ticket_issue is not None
        else _Log(day, user, project_client, "implementation", hours)
        for day, user, hours, ticket_issue, ticket_client, project_client in db.execute(query)
    ]
    if client is not None:
        logs = [log for log in logs if client.matches(log.client_id)]
    users = users_by_id(db, {log.user_id for log in logs})
    client_rows = clients.by_id(db, [log.client_id for log in logs])

    def user_name(user: uuid.UUID) -> str:
        found = users.get(user)
        return found.display_name.lower() if found else ""

    def user_out(user: uuid.UUID) -> dict[str, Any] | None:
        found = users.get(user)
        return user_brief(found) if found else {"id": user}

    def client_of(client_id: uuid.UUID | None) -> Client | None:
        return client_rows.get(client_id) if client_id is not None else None

    def client_sort(client_id: uuid.UUID | None) -> str:
        # Clients by name, "no client" last.
        found = client_of(client_id)
        return "0" + found.name.lower() if found else "1"

    def group(keys: Any, items: Iterable[_Log]) -> dict[Any, list[_Log]]:
        groups: dict[Any, list[_Log]] = {}
        for log in items:
            groups.setdefault(keys(log), []).append(log)
        return groups

    rows = (
        [
            {
                "date": day,
                "user": user_out(user),
                "client": clients.brief(client_of(client_id)),
                "kind": kind,
                "hours": _hours(_sum(group_logs)),
            }
            for (day, user, client_id, kind), group_logs in sorted(
                group(lambda log: (log.date, log.user_id, log.client_id, log.kind), logs).items(),
                key=lambda kv: (
                    kv[0][0],
                    user_name(kv[0][1]),
                    str(kv[0][1]),
                    client_sort(kv[0][2]),
                    kv[0][3],
                ),
            )
        ]
        if include_rows
        else None
    )
    by_user_day = [
        {
            "date": day,
            "user": user_out(user),
            "support_hours": _hours(_sum(day_logs, "support")),
            "implementation_hours": _hours(_sum(day_logs, "implementation")),
            "total_hours": _hours(_sum(day_logs)),
            "clients": [
                {
                    "client": clients.brief(client_of(client_id)),
                    "support_hours": _hours(_sum(client_logs, "support")),
                    "implementation_hours": _hours(_sum(client_logs, "implementation")),
                }
                for client_id, client_logs in sorted(
                    group(lambda log: log.client_id, day_logs).items(),
                    key=lambda kv: client_sort(kv[0]),
                )
            ],
        }
        for (day, user), day_logs in sorted(
            group(lambda log: (log.date, log.user_id), logs).items(),
            key=lambda kv: (kv[0][0], user_name(kv[0][1]), str(kv[0][1])),
        )
    ]
    by_client = [
        {
            "client": clients.brief(client_of(client_id)),
            "support_hours": _hours(_sum(client_logs, "support")),
            "implementation_hours": _hours(_sum(client_logs, "implementation")),
            "total_hours": _hours(_sum(client_logs)),
        }
        for client_id, client_logs in sorted(
            group(lambda log: log.client_id, logs).items(),
            key=lambda kv: (-_sum(kv[1]), client_sort(kv[0])),
        )
    ]
    return {
        **({"rows": rows} if rows is not None else {}),
        "by_user_day": by_user_day,
        "by_client": by_client,
        "totals": {
            "support_hours": _hours(_sum(logs, "support")),
            "implementation_hours": _hours(_sum(logs, "implementation")),
            "total_hours": _hours(_sum(logs)),
        },
    }
