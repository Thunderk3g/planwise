"""Service desk tickets (docs/ticketing.md).

A ticket is an ordinary issue in a service desk project plus a `tickets` row. This module has
the SLA states, the hooks the issue and comment paths call, the agent side (desk settings,
request types, the queue), the requester side (desks, raising a ticket, the conversation,
resolving and rating) and the hourly SLA alert task.
"""

from __future__ import annotations

import base64
import json
import re
import uuid
from collections.abc import Sequence
from datetime import datetime, timedelta
from decimal import Decimal
from typing import Any

from sqlalchemy import and_, case, func, or_, select
from sqlalchemy.orm import Session

from app.authz import Ctx
from app.config import Settings
from app.core.errors import AppError
from app.core.markdown import mentioned_user_ids, render
from app.core.session import iso
from app.core.text import clean, clean_line
from app.models import (
    Client,
    Comment,
    EscalationContact,
    Issue,
    Project,
    ProjectMember,
    RequestType,
    Status,
    Ticket,
    TimeLog,
    User,
)
from app.services import clients
from app.services.common import (
    audit,
    counted_time,
    field_error,
    user_brief,
    users_by_id,
    utcnow,
)
from app.services.notify import notify
from app.services.ticket_levels import (
    ClientFilter,
    check_level,
    due_times,
    escalation_contacts_out,
    levels_out,
    set_escalation_contacts,
    set_levels,
)

AT_RISK_SHARE = 0.25
MAX_INTRO = 5000
MAX_PORTAL_TITLE = 200
MAX_PORTAL_DESCRIPTION = 50_000
SLA_ALERT_DAYS = 7  # how far back the hourly alert task looks for a missed target
MAX_QUEUE_OFFSET = 1_000_000  # no real page is further in; larger numbers break the query
QUEUE_VIEWS = ("open", "unassigned", "mine", "breached", "waiting_on_requester", "resolved")
PORTAL_STATES = ("open", "closed", "all")


# --- tickets as agents see them -------------------------------------------------------------
def sla_state(
    created_at: datetime, due_at: datetime | None, met_at: datetime | None, now: datetime
) -> str:
    """The state of one SLA target: none, on_track, at_risk, breached, met or missed."""
    if due_at is None:
        return "none"
    if met_at is not None:
        return "met" if met_at <= due_at else "missed"
    if now > due_at:
        return "breached"
    window = (due_at - created_at).total_seconds()
    left = (due_at - now).total_seconds()
    return "at_risk" if window > 0 and left <= window * AT_RISK_SHARE else "on_track"


def elapsed_hours(ticket: Ticket, issue: Issue, now: datetime) -> float:
    """Hours from the ticket's creation to its resolution (or now), to one decimal place."""
    return round(((issue.resolved_at or now) - ticket.created_at).total_seconds() / 3600, 1)


def ticket_out(
    ticket: Ticket,
    issue: Issue,
    requester: User | None,
    request_type: RequestType | None,
    client: Client | None = None,
    logged_hours: Decimal = Decimal(0),
    now: datetime | None = None,
) -> dict[str, Any]:
    at = now or utcnow()
    return {
        "requester": {
            "id": requester.id,
            "display_name": requester.display_name,
            "email": requester.email,
        }
        if requester
        else None,
        "request_type": {"id": request_type.id, "name": request_type.name}
        if request_type
        else None,
        "client": clients.brief(client),
        "level": ticket.level,
        "waiting_on": ticket.waiting_on,
        "first_responded_at": ticket.first_responded_at,
        "first_response": {
            "due_at": ticket.first_response_due_at,
            "state": sla_state(
                ticket.created_at, ticket.first_response_due_at, ticket.first_responded_at, at
            ),
        },
        "resolution": {
            "due_at": ticket.resolution_due_at,
            "state": sla_state(ticket.created_at, ticket.resolution_due_at, issue.resolved_at, at),
        },
        "elapsed_hours": elapsed_hours(ticket, issue, at),
        "logged_hours": float(round(logged_hours, 2)),
        "satisfaction": ticket.satisfaction,
        "satisfaction_comment": ticket.satisfaction_comment,
        "rated_at": ticket.rated_at,
        "created_at": ticket.created_at,
    }


def ticket_out_for(db: Session, issue: Issue) -> dict[str, Any] | None:
    """The ticket block of an issue's detail, or None when the issue is not a ticket."""
    ticket = db.get(Ticket, issue.id)
    if ticket is None:
        return None
    return tickets_out(db, [(ticket, issue)])[issue.id]


def tickets_out(
    db: Session, rows: Sequence[tuple[Ticket, Issue]]
) -> dict[uuid.UUID, dict[str, Any]]:
    """Ticket outputs for a batch of (ticket, issue) pairs, loaded in a few queries."""
    users = users_by_id(db, {ticket.requester_id for ticket, _ in rows})
    type_ids = {ticket.request_type_id for ticket, _ in rows if ticket.request_type_id}
    types = (
        {t.id: t for t in db.scalars(select(RequestType).where(RequestType.id.in_(type_ids)))}
        if type_ids
        else {}
    )
    client_rows = clients.by_id(db, [ticket.client_id for ticket, _ in rows])
    issue_ids = [issue.id for _, issue in rows]
    hours: dict[uuid.UUID, Decimal] = (
        dict(
            db.execute(  # type: ignore[arg-type]
                select(TimeLog.issue_id, func.sum(TimeLog.hours))
                .where(TimeLog.issue_id.in_(issue_ids), counted_time())
                .group_by(TimeLog.issue_id)
            ).all()
        )
        if issue_ids
        else {}
    )
    now = utcnow()
    return {
        issue.id: ticket_out(
            ticket,
            issue,
            users.get(ticket.requester_id),
            types.get(ticket.request_type_id) if ticket.request_type_id else None,
            client_rows.get(ticket.client_id) if ticket.client_id else None,
            hours.get(issue.id, Decimal(0)),
            now,
        )
        for ticket, issue in rows
    }


def excerpt(markdown: str, limit: int = 140) -> str:
    """A short plain-text excerpt of markdown for notification payloads."""
    plain = re.sub(r"\s+", " ", markdown).strip()
    return plain if len(plain) <= limit else plain[: limit - 1] + "…"


def _key(project: Project, issue: Issue) -> str:
    return f"{project.key}-{issue.number}"


def desk_admins(db: Session, project_id: uuid.UUID) -> list[uuid.UUID]:
    return list(
        db.scalars(
            select(ProjectMember.user_id)
            .join(User, User.id == ProjectMember.user_id)
            .where(
                ProjectMember.project_id == project_id,
                ProjectMember.role == "admin",
                User.is_active.is_(True),
            )
        )
    )


# --- hooks from the issue and comment paths -------------------------------------------------
def on_status_changed(
    db: Session,
    settings: Settings,
    project: Project,
    issue: Issue,
    old_status: Status,
    new_status: Status,
    actor_id: uuid.UUID | None,
) -> None:
    """Called from issues.apply_status: tell the requester when the category changes."""
    if old_status.category == new_status.category:
        return
    ticket = db.get(Ticket, issue.id)
    if ticket is None:
        return
    now = utcnow()
    ticket.updated_at = now
    ticket.last_public_activity_at = now
    if new_status.category == "done":
        ticket.waiting_on = "requester"
    elif old_status.category == "done":
        ticket.waiting_on = "agent"
    notify(
        db,
        settings,
        kind="ticket_status",
        recipients=[ticket.requester_id],
        actor_id=actor_id,
        project_id=project.id,
        issue_id=issue.id,
        payload={
            "issue_key": _key(project, issue),
            "title": issue.title,
            "issue_title": issue.title,
            "status": new_status.name,
            "category": new_status.category,
        },
        ticket_issue_id=issue.id,
    )


def _first_status(db: Session, project_id: uuid.UUID, category: str) -> Status:
    return db.scalars(
        select(Status)
        .where(Status.project_id == project_id, Status.category == category)
        .order_by(Status.position)
        .limit(1)
    ).one()


def on_comment_added(ctx: Ctx, project: Project, issue: Issue, comment: Comment) -> None:
    """Called after a comment is added to an issue (staff app and portal alike).

    On a ticket, a public reply from anyone but the requester is an agent reply: it meets the
    first-response target, waits on the requester and notifies them. A reply from the
    requester waits on the agents and reopens a resolved ticket. Internal notes change nothing.
    """
    from app.services.issues import apply_status

    if comment.is_internal:
        return
    db = ctx.db
    ticket = db.get(Ticket, issue.id)
    if ticket is None:
        return
    now = utcnow()
    ticket.last_public_activity_at = now
    ticket.updated_at = now
    if comment.author_id == ticket.requester_id:
        ticket.waiting_on = "agent"
        status = db.get(Status, issue.status_id)
        if status is not None and status.category == "done":
            reopen = _first_status(db, project.id, "todo")
            apply_status(
                db,
                ctx.settings,
                project,
                issue,
                reopen,
                ctx.actor.user_id,
                ctx.actor.display_name,
            )
            issue.updated_at = now
        return
    if ticket.first_responded_at is None:
        ticket.first_responded_at = comment.created_at
    ticket.waiting_on = "requester"
    notify(
        db,
        ctx.settings,
        kind="ticket_reply",
        recipients=[ticket.requester_id],
        actor_id=comment.author_id,
        project_id=project.id,
        issue_id=issue.id,
        payload={
            "issue_key": _key(project, issue),
            "title": issue.title,
            "issue_title": issue.title,
            "author_name": ctx.actor.display_name,
            "actor_name": ctx.actor.display_name,
            "excerpt": excerpt(comment.body_md),
        },
        ticket_issue_id=issue.id,
    )


# --- agent side: desk settings and request types --------------------------------------------
def request_type_out(
    request_type: RequestType, assignee: User | None, open_tickets: int
) -> dict[str, Any]:
    return {
        "id": request_type.id,
        "name": request_type.name,
        "description": request_type.description,
        "form_hint": request_type.form_hint,
        "default_priority": request_type.default_priority,
        "default_level": request_type.default_level,
        "first_response_hours": request_type.first_response_hours,
        "resolution_hours": request_type.resolution_hours,
        "default_assignee": user_brief(assignee),
        "position": request_type.position,
        "is_active": request_type.is_active,
        "open_tickets": open_tickets,
    }


def _request_types_out(
    db: Session, project_id: uuid.UUID, types: Sequence[RequestType]
) -> list[dict[str, Any]]:
    counts = dict(
        db.execute(
            select(Ticket.request_type_id, func.count())
            .join(Issue, Issue.id == Ticket.issue_id)
            .join(Status, Status.id == Issue.status_id)
            .where(
                Ticket.project_id == project_id,
                Ticket.request_type_id.is_not(None),
                Issue.deleted_at.is_(None),
                Status.category != "done",
            )
            .group_by(Ticket.request_type_id)
        ).all()
    )
    users = users_by_id(db, {t.default_assignee_id for t in types})
    return [
        request_type_out(
            t,
            users.get(t.default_assignee_id) if t.default_assignee_id else None,
            int(counts.get(t.id, 0)),
        )
        for t in types
    ]


def service_desk_out(db: Session, project: Project) -> dict[str, Any]:
    types = db.scalars(
        select(RequestType)
        .where(RequestType.project_id == project.id)
        .order_by(RequestType.position, RequestType.name)
    ).all()
    return {
        "enabled": project.service_desk_enabled,
        "portal_intro": project.portal_intro,
        "portal_intro_html": render(project.portal_intro),
        "request_types": _request_types_out(db, project.id, types),
        "levels": levels_out(db, project.id),
        "escalation_contacts": escalation_contacts_out(db, project.id),
    }


def update_service_desk(ctx: Ctx, changes: dict[str, Any]) -> dict[str, Any]:
    from app.services.projects import touch
    from app.services.workflow import lock_project

    assert ctx.project is not None
    project = lock_project(ctx.db, ctx.project.id)
    changed: dict[str, Any] = {}
    enabled = changes.get("enabled")
    if enabled is not None and enabled != project.service_desk_enabled:
        project.service_desk_enabled = enabled
        changed["enabled"] = enabled
    if "portal_intro" in changes:
        intro = clean(changes["portal_intro"] or "").strip()
        if len(intro) > MAX_INTRO:
            raise field_error("portal_intro", f"Use at most {MAX_INTRO} characters.")
        if intro != project.portal_intro:
            project.portal_intro = intro
            changed["portal_intro"] = True
    if changes.get("levels") is not None:
        set_levels(ctx.db, project.id, changes["levels"])
        changed["levels"] = [level["level"] for level in changes["levels"]]
    if "escalation_user_ids" in changes:
        ids = changes["escalation_user_ids"]
        if ids is None:
            raise field_error("escalation_user_ids", "Give a list of people (it can be empty).")
        changed["escalation_user_ids"] = set_escalation_contacts(ctx.db, project.id, ids)
    if changed:
        touch(project)
        audit(
            ctx.db,
            ctx.actor.user_id,
            "project.service_desk_updated",
            target_type="project",
            target_id=project.id,
            ip=ctx.ip,
            details=changed,
        )
    ctx.db.flush()
    return service_desk_out(ctx.db, project)


def _type_name(value: str | None) -> str:
    name = clean_line(value or "")
    if not name:
        raise field_error("name", "Give the request type a name.")
    if len(name) > 80:
        raise field_error("name", "Use at most 80 characters.")
    return name


def _text(value: str | None, field: str, limit: int) -> str:
    text = clean(value or "").strip()
    if len(text) > limit:
        raise field_error(field, f"Use at most {limit} characters.")
    return text


def _check_unique_type(
    db: Session, project_id: uuid.UUID, name: str, own_id: uuid.UUID | None
) -> None:
    query = select(RequestType.id).where(
        RequestType.project_id == project_id, func.lower(RequestType.name) == name.lower()
    )
    if own_id is not None:
        query = query.where(RequestType.id != own_id)
    if db.scalar(query) is not None:
        raise AppError("conflict", message="A request type with this name already exists.")


def _check_assignee(db: Session, project_id: uuid.UUID, user_id: uuid.UUID | None) -> None:
    """The default assignee must be able to work tickets: a member or admin of the desk."""
    if user_id is None:
        return
    found = db.scalar(
        select(ProjectMember.user_id)
        .join(User, User.id == ProjectMember.user_id)
        .where(
            ProjectMember.project_id == project_id,
            ProjectMember.user_id == user_id,
            ProjectMember.role.in_(("member", "admin")),
            User.is_active.is_(True),
        )
    )
    if found is None:
        raise field_error("default_assignee_id", "Choose a member of this project who can edit.")


def create_request_type(ctx: Ctx, data: dict[str, Any]) -> dict[str, Any]:
    from app.services.workflow import lock_project

    assert ctx.project is not None
    db = ctx.db
    project = lock_project(db, ctx.project.id)
    name = _type_name(data.get("name"))
    _check_unique_type(db, project.id, name, None)
    _check_assignee(db, project.id, data.get("default_assignee_id"))
    highest = db.scalar(
        select(func.max(RequestType.position)).where(RequestType.project_id == project.id)
    )
    position = data.get("position")
    is_active = data.get("is_active")
    request_type = RequestType(
        project_id=project.id,
        name=name,
        description=_text(data.get("description"), "description", 500),
        form_hint=_text(data.get("form_hint"), "form_hint", 2000),
        default_priority=data.get("default_priority") or 3,
        default_level="L1"
        if data.get("default_level") is None
        else check_level(data["default_level"], "default_level"),
        first_response_hours=data.get("first_response_hours"),
        resolution_hours=data.get("resolution_hours"),
        default_assignee_id=data.get("default_assignee_id"),
        position=position if position is not None else (0 if highest is None else highest + 1),
        is_active=True if is_active is None else is_active,
    )
    db.add(request_type)
    db.flush()
    audit(
        db,
        ctx.actor.user_id,
        "request_type.created",
        target_type="request_type",
        target_id=request_type.id,
        ip=ctx.ip,
        details={"name": name},
    )
    return _request_types_out(db, project.id, [request_type])[0]


def update_request_type(ctx: Ctx, changes: dict[str, Any]) -> dict[str, Any]:
    from app.services.workflow import lock_project

    request_type: RequestType = ctx.resource
    db = ctx.db
    lock_project(db, request_type.project_id)
    if "name" in changes:
        name = _type_name(changes["name"])
        _check_unique_type(db, request_type.project_id, name, request_type.id)
        request_type.name = name
    if "description" in changes:
        request_type.description = _text(changes["description"], "description", 500)
    if "form_hint" in changes:
        request_type.form_hint = _text(changes["form_hint"], "form_hint", 2000)
    if changes.get("default_priority") is not None:
        request_type.default_priority = changes["default_priority"]
    if "default_level" in changes:
        request_type.default_level = check_level(changes["default_level"], "default_level")
    if "first_response_hours" in changes:
        request_type.first_response_hours = changes["first_response_hours"]
    if "resolution_hours" in changes:
        request_type.resolution_hours = changes["resolution_hours"]
    if "default_assignee_id" in changes:
        _check_assignee(db, request_type.project_id, changes["default_assignee_id"])
        request_type.default_assignee_id = changes["default_assignee_id"]
    if changes.get("position") is not None:
        request_type.position = changes["position"]
    if changes.get("is_active") is not None:
        request_type.is_active = changes["is_active"]
    request_type.updated_at = utcnow()
    audit(
        db,
        ctx.actor.user_id,
        "request_type.updated",
        target_type="request_type",
        target_id=request_type.id,
        ip=ctx.ip,
        details={"fields": sorted(changes)},
    )
    db.flush()
    return _request_types_out(db, request_type.project_id, [request_type])[0]


def deactivate_request_type(ctx: Ctx) -> None:
    """Request types are never deleted (tickets keep pointing at them); they are deactivated."""
    request_type: RequestType = ctx.resource
    if not request_type.is_active:
        return
    request_type.is_active = False
    request_type.updated_at = utcnow()
    audit(
        ctx.db,
        ctx.actor.user_id,
        "request_type.deactivated",
        target_type="request_type",
        target_id=request_type.id,
        ip=ctx.ip,
        details={"name": request_type.name},
    )
    ctx.db.flush()


# --- agent side: the queue ------------------------------------------------------------------
def _view_conditions(view: str, actor_id: uuid.UUID, now: datetime) -> list[Any]:
    """What puts a ticket in a queue view, as conditions on Ticket, Issue and Status."""
    if view == "resolved":
        return [Status.category == "done"]
    not_done = Status.category != "done"
    if view == "unassigned":
        return [not_done, Issue.assignee_id.is_(None)]
    if view == "mine":
        return [not_done, Issue.assignee_id == actor_id]
    if view == "breached":
        return [
            not_done,
            or_(
                and_(Ticket.first_responded_at.is_(None), Ticket.first_response_due_at < now),
                Ticket.resolution_due_at < now,
            ),
        ]
    if view == "waiting_on_requester":
        return [not_done, Ticket.waiting_on == "requester"]
    return [not_done]


def urgency_order() -> tuple[Any, ...]:
    """The open queue's order. Most urgent SLA first: the earliest unmet due time, then
    priority, then the oldest."""
    first_response_first = and_(
        Ticket.first_responded_at.is_(None),
        Ticket.first_response_due_at.is_not(None),
        or_(
            Ticket.resolution_due_at.is_(None),
            Ticket.first_response_due_at < Ticket.resolution_due_at,
        ),
    )
    due = case((first_response_first, Ticket.first_response_due_at), else_=Ticket.resolution_due_at)
    return (due.is_(None), due, Issue.priority, Ticket.created_at, Issue.id)


def _encode_offset(offset: int) -> str:
    raw = json.dumps(["queue", offset], separators=(",", ":")).encode()
    return base64.urlsafe_b64encode(raw).decode().rstrip("=")


def _decode_offset(cursor: str) -> int:
    try:
        padded = cursor + "=" * (-len(cursor) % 4)
        value = json.loads(base64.urlsafe_b64decode(padded.encode()))
        if (
            not isinstance(value, list)
            or len(value) != 2
            or value[0] != "queue"
            or not isinstance(value[1], int)
            or isinstance(value[1], bool)
            or not 0 <= value[1] <= MAX_QUEUE_OFFSET
        ):
            raise ValueError("bad cursor")
        return value[1]
    except (ValueError, TypeError) as exc:
        raise field_error("cursor", "This list changed. Reload the page.") from exc


def queue(
    ctx: Ctx,
    view: str,
    request_type_id: uuid.UUID | None,
    cursor: str | None,
    limit: int,
    client: ClientFilter | None = None,
    level: str | None = None,
) -> dict[str, Any]:
    from app.services.issues import issues_out

    assert ctx.project is not None
    db = ctx.db
    now = utcnow()
    base = (
        select(Ticket, Issue)
        .join(Issue, Issue.id == Ticket.issue_id)
        .join(Status, Status.id == Issue.status_id)
        .where(Ticket.project_id == ctx.project.id, Issue.deleted_at.is_(None))
    )
    if request_type_id is not None:
        base = base.where(Ticket.request_type_id == request_type_id)
    if client is not None:
        base = base.where(client.condition(Ticket.client_id))
    if level is not None:
        base = base.where(Ticket.level == level)
    # The badge of every view but "resolved", counted in one pass over the desk's tickets.
    counted = [name for name in QUEUE_VIEWS if name != "resolved"]
    row = db.execute(
        base.with_only_columns(
            *[
                func.count().filter(*_view_conditions(name, ctx.actor.user_id, now))
                for name in counted
            ]
        )
    ).one()
    counts = {name: int(value) for name, value in zip(counted, row, strict=True)}

    selected = base.where(*_view_conditions(view, ctx.actor.user_id, now))
    if view == "resolved":
        ordered = selected.order_by(Issue.resolved_at.desc(), Issue.id.desc())
    else:
        ordered = selected.order_by(*urgency_order())
    offset = _decode_offset(cursor) if cursor else 0
    page = db.execute(ordered.offset(offset).limit(limit + 1)).all()
    shown = [(row[0], row[1]) for row in page[:limit]]
    issues = issues_out(db, [issue for _, issue in shown])
    tickets = tickets_out(db, shown)
    return {
        "items": [
            {"issue": issue, "ticket": tickets[pair[1].id]}
            for pair, issue in zip(shown, issues, strict=True)
        ],
        "counts": counts,
        "next_cursor": _encode_offset(offset + limit) if len(page) > limit else None,
    }


# --- requester side: desks and raising a ticket ----------------------------------------------
def desks(db: Session) -> list[dict[str, Any]]:
    """Every enabled, live desk with its active request types; desks without any are left out."""
    projects = db.scalars(
        select(Project)
        .where(Project.service_desk_enabled.is_(True), Project.is_archived.is_(False))
        .order_by(Project.name)
    ).all()
    types: dict[uuid.UUID, list[RequestType]] = {}
    if projects:
        for request_type in db.scalars(
            select(RequestType)
            .where(
                RequestType.project_id.in_([p.id for p in projects]),
                RequestType.is_active.is_(True),
            )
            .order_by(RequestType.position, RequestType.name)
        ):
            types.setdefault(request_type.project_id, []).append(request_type)
    return [
        {
            "key": project.key,
            "name": project.name,
            "portal_intro": project.portal_intro,
            "portal_intro_html": render(project.portal_intro, portal=True),
            "request_types": [
                {
                    "id": t.id,
                    "name": t.name,
                    "description": t.description,
                    "form_hint": t.form_hint,
                    "default_level": t.default_level,
                }
                for t in types[project.id]
            ],
        }
        for project in projects
        if project.id in types
    ]


# How long a request id sent with a new ticket is remembered.
REQUEST_ID_SECONDS = 24 * 60 * 60


def _request_key(ctx: Ctx, request_id: str) -> str:
    return f"ticket:{ctx.actor.user_id}:{request_id}"


def _raised_before(ctx: Ctx, project: Project, request_id: str) -> tuple[Ticket, Issue] | None:
    """The ticket an earlier request with this id created, if it is still there."""
    remembered = ctx.request.app.state.limiter.recall(_request_key(ctx, request_id))
    try:
        issue_id = uuid.UUID(remembered) if remembered else None
    except ValueError:
        issue_id = None
    if issue_id is None:
        return None
    row = ctx.db.execute(
        select(Ticket, Issue)
        .join(Issue, Issue.id == Ticket.issue_id)
        .where(
            Ticket.issue_id == issue_id,
            Ticket.project_id == project.id,
            Ticket.requester_id == ctx.actor.user_id,
            Issue.deleted_at.is_(None),
        )
    ).first()
    return (row[0], row[1]) if row else None


def create_ticket(ctx: Ctx, data: dict[str, Any]) -> tuple[Ticket, Issue, bool]:
    """The issue and its ticket row, from a requester's form (docs/ticketing.md, lifecycle 1).

    With a `request_id` the form can be sent again safely: when the answer to the first try
    was lost (a timeout), the second try gets the ticket the first one created instead of a
    second ticket. The last value says whether a ticket was created now.
    """
    from app.services import automation
    from app.services.attachments import claim_for_text
    from app.services.issues import insert_issue
    from app.services.projects import is_member
    from app.services.workflow import lock_project

    assert ctx.project is not None
    db = ctx.db
    request_type = db.scalar(
        select(RequestType).where(
            RequestType.id == data.get("request_type_id"),
            RequestType.project_id == ctx.project.id,
            RequestType.is_active.is_(True),
        )
    )
    if request_type is None:
        raise field_error("request_type_id", "Choose one of this desk's request types.")
    title = clean_line(data.get("title") or "")
    if not title:
        raise field_error("title", "Give it a short title.")
    if len(title) > MAX_PORTAL_TITLE:
        raise field_error("title", f"Use at most {MAX_PORTAL_TITLE} characters.")
    description = clean(data.get("description") or "").strip()
    if len(description) > MAX_PORTAL_DESCRIPTION:
        raise field_error("description", f"Use at most {MAX_PORTAL_DESCRIPTION} characters.")

    project = lock_project(db, ctx.project.id)
    # Under the project lock: a second try that arrives while the first is still being saved
    # waits here until that one is committed, and then finds its ticket.
    request_id = data.get("request_id")
    if request_id:
        earlier = _raised_before(ctx, project, request_id)
        if earlier is not None:
            return earlier[0], earlier[1], False
    # The default assignee may have left the desk since the type was set up.
    assignee = request_type.default_assignee_id
    if assignee is not None and not is_member(db, project.id, assignee):
        assignee = None
    issue = insert_issue(
        db,
        project,
        ctx.actor.user_id,
        {
            "title": title,
            "description_md": description,
            "type": "task",
            "priority": request_type.default_priority,
            "assignee_id": assignee,
            "reporter_id": ctx.actor.user_id,
        },
    )
    ticket = add_ticket(db, project, issue, request_type, ctx.actor.user_id, issue.created_at)
    claim_for_text(ctx, issue, None, description)
    _notify_created(
        db, ctx.settings, project, issue, request_type, assignee, ctx.actor.user_id,
        ctx.actor.display_name,
    )  # fmt: skip
    automation.run_rules(
        db,
        ctx.settings,
        project,
        issue,
        "created",
        None,
        ctx.actor.user_id,
        ctx.actor.display_name,
    )
    db.flush()
    if request_id:
        ctx.request.app.state.limiter.remember(
            _request_key(ctx, request_id), str(issue.id), REQUEST_ID_SECONDS
        )
    return ticket, issue, True


def add_ticket(
    db: Session,
    project: Project,
    issue: Issue,
    request_type: RequestType,
    requester_id: uuid.UUID,
    at: datetime,
) -> Ticket:
    """The ticket row for a new issue raised at `at`, with its level and SLA due times. The
    ticket's client is the requester's, else the desk project's (docs/support-operations.md)."""
    requester_client = db.scalar(select(User.client_id).where(User.id == requester_id))
    first_response_due, resolution_due = due_times(
        db, project.id, request_type, request_type.default_level, at
    )
    ticket = Ticket(
        issue_id=issue.id,
        project_id=project.id,
        request_type_id=request_type.id,
        requester_id=requester_id,
        client_id=requester_client or project.client_id,
        level=request_type.default_level,
        first_response_due_at=first_response_due,
        resolution_due_at=resolution_due,
        waiting_on="agent",
        last_public_activity_at=at,
        created_at=at,
        updated_at=at,
    )
    db.add(ticket)
    db.flush()
    return ticket


def _notify_created(
    db: Session,
    settings: Settings,
    project: Project,
    issue: Issue,
    request_type: RequestType,
    assignee: uuid.UUID | None,
    requester_id: uuid.UUID,
    requester_name: str,
) -> None:
    """The default assignee hears of a new ticket, or every desk admin when there is none."""
    recipients = [assignee] if assignee is not None else desk_admins(db, project.id)
    notify(
        db,
        settings,
        kind="ticket_created",
        recipients=recipients,
        actor_id=requester_id,
        project_id=project.id,
        issue_id=issue.id,
        payload={
            "issue_key": _key(project, issue),
            "title": issue.title,
            "issue_title": issue.title,
            "actor_name": requester_name,
            "requester_name": requester_name,
            "request_type": request_type.name,
        },
    )


def raise_ticket(
    db: Session,
    settings: Settings,
    project: Project,
    request_type: RequestType,
    requester: User,
    title: str,
    description: str,
    at: datetime,
) -> tuple[Ticket, Issue]:
    """A ticket as create_ticket makes it, raised at `at` (the demo seed uses this)."""
    from app.services.issues import insert_issue
    from app.services.projects import is_member

    assignee = request_type.default_assignee_id
    if assignee is not None and not is_member(db, project.id, assignee):
        assignee = None
    issue = insert_issue(
        db,
        project,
        requester.id,
        {
            "title": title,
            "description_md": description,
            "type": "task",
            "priority": request_type.default_priority,
            "assignee_id": assignee,
            "reporter_id": requester.id,
        },
    )
    issue.created_at = at
    issue.updated_at = at
    ticket = add_ticket(db, project, issue, request_type, requester.id, at)
    _notify_created(
        db, settings, project, issue, request_type, assignee, requester.id, requester.display_name
    )
    return ticket, issue


# --- requester side: their tickets and the conversation -------------------------------------
MY_TICKETS_MAX = 500


def my_tickets(
    db: Session, user_id: uuid.UUID, state: str, limit: int = MY_TICKETS_MAX, offset: int = 0
) -> tuple[list[dict[str, Any]], int]:
    """One page of the signed-in person's tickets, newest activity first, and how many there
    are in all: the list used to stop at 500 without saying so."""
    query = (
        select(Ticket, Issue, Status, Project)
        .join(Issue, Issue.id == Ticket.issue_id)
        .join(Status, Status.id == Issue.status_id)
        .join(Project, Project.id == Issue.project_id)
        .where(Ticket.requester_id == user_id, Issue.deleted_at.is_(None))
    )
    if state == "closed":
        query = query.where(Status.category == "done")
    elif state != "all":
        query = query.where(Status.category != "done")
    total = int(db.scalar(select(func.count()).select_from(query.subquery())) or 0)
    # The id breaks ties, so tickets keep one order from page to page.
    rows = db.execute(
        query.order_by(
            Ticket.last_public_activity_at.desc(), Ticket.created_at.desc(), Issue.id.desc()
        )
        .offset(offset)
        .limit(limit)
    ).all()
    type_ids = {row[0].request_type_id for row in rows if row[0].request_type_id}
    types = (
        {t.id: t for t in db.scalars(select(RequestType).where(RequestType.id.in_(type_ids)))}
        if type_ids
        else {}
    )
    result = []
    for ticket, issue, status, project in rows:
        request_type = types.get(ticket.request_type_id) if ticket.request_type_id else None
        result.append(
            {
                "key": _key(project, issue),
                "title": issue.title,
                "desk": {"key": project.key, "name": project.name},
                "request_type": {"id": request_type.id, "name": request_type.name}
                if request_type
                else None,
                "status": {"name": status.name, "category": status.category},
                "waiting_on": ticket.waiting_on,
                "created_at": ticket.created_at,
                # Public activity only: the item's own time also moves with internal notes
                # and edits the requester must not learn about.
                "updated_at": ticket.last_public_activity_at,
                "resolved": status.category == "done",
            }
        )
    return result, total


def _portal_comment_out(
    comment: Comment,
    author: User | None,
    requester_id: uuid.UUID,
    names: dict[uuid.UUID, str],
) -> dict[str, Any]:
    return {
        "id": comment.id,
        "author": {"id": author.id, "display_name": author.display_name} if author else None,
        "is_agent": comment.author_id != requester_id,
        "body": comment.body_md,
        "body_html": render(comment.body_md, names, portal=True),
        "created_at": comment.created_at,
    }


def portal_ticket_out(
    db: Session, project: Project, ticket: Ticket, issue: Issue
) -> dict[str, Any]:
    """The requester's view of a ticket: public comments only, portal download links."""
    from app.services.attachments import list_for_issue

    status = db.get(Status, issue.status_id)
    assert status is not None
    request_type = db.get(RequestType, ticket.request_type_id) if ticket.request_type_id else None
    comments = db.scalars(
        select(Comment)
        .where(
            Comment.issue_id == issue.id,
            Comment.is_internal.is_(False),
            Comment.deleted_at.is_(None),
        )
        .order_by(Comment.created_at, Comment.id)
    ).all()
    ids: set[uuid.UUID | None] = {ticket.requester_id, issue.assignee_id}
    ids |= mentioned_user_ids(issue.description_md)
    for comment in comments:
        ids |= {comment.author_id} | mentioned_user_ids(comment.body_md)
    users = users_by_id(db, ids)
    names = {u.id: u.display_name for u in users.values()}
    requester = users.get(ticket.requester_id)
    assignee = users.get(issue.assignee_id) if issue.assignee_id else None
    return {
        "key": _key(project, issue),
        "title": issue.title,
        "description": issue.description_md,
        "description_html": render(issue.description_md, names, portal=True),
        "desk": {"key": project.key, "name": project.name},
        "request_type": {"id": request_type.id, "name": request_type.name}
        if request_type
        else None,
        "status": {"name": status.name, "category": status.category},
        "assignee": {"id": assignee.id, "display_name": assignee.display_name}
        if assignee
        else None,
        "requester": {"id": requester.id, "display_name": requester.display_name}
        if requester
        else None,
        "waiting_on": ticket.waiting_on,
        "resolved": status.category == "done",
        "created_at": ticket.created_at,
        "updated_at": ticket.last_public_activity_at,
        "resolved_at": issue.resolved_at,
        "satisfaction": ticket.satisfaction,
        "satisfaction_comment": ticket.satisfaction_comment,
        "attachments": list_for_issue(db, issue, portal=True, exclude_internal=True),
        "comments": [
            _portal_comment_out(c, users.get(c.author_id), ticket.requester_id, names)
            for c in comments
        ],
    }


def add_portal_comment(ctx: Ctx, body: str) -> dict[str, Any]:
    """A requester's reply (lifecycle 3): notifies the agents and reopens a resolved ticket."""
    from app.services.attachments import claim_for_text
    from app.services.issues import MAX_TEXT, event, lock_issue, require_live

    ticket, issue = ctx.resource
    project = ctx.project
    assert project is not None
    db = ctx.db
    require_live(issue)
    text = clean(body or "").strip()
    if not text:
        raise field_error("body", "Write something first.")
    if len(text.encode("utf-8")) > MAX_TEXT:
        raise field_error("body", "The comment is too long (100 KB at most).")
    issue = lock_issue(db, issue)
    comment = Comment(issue_id=issue.id, author_id=ctx.actor.user_id, body_md=text)
    db.add(comment)
    db.flush()
    claim_for_text(ctx, issue, comment.id, text)
    event(db, issue, ctx.actor.user_id, "comment_added", new={"comment_id": str(comment.id)})
    issue.updated_at = utcnow()
    commenters = set(
        db.scalars(
            select(Comment.author_id).where(
                Comment.issue_id == issue.id, Comment.deleted_at.is_(None)
            )
        )
    )
    notify(
        db,
        ctx.settings,
        kind="commented",
        recipients={issue.assignee_id, issue.reporter_id} | commenters,
        actor_id=ctx.actor.user_id,
        project_id=project.id,
        issue_id=issue.id,
        payload={
            "issue_key": _key(project, issue),
            "issue_title": issue.title,
            "actor_name": ctx.actor.display_name,
            "comment_id": str(comment.id),
        },
    )
    on_comment_added(ctx, project, issue, comment)
    db.flush()
    users = users_by_id(db, {comment.author_id} | mentioned_user_ids(text))  # type: ignore[arg-type]
    return _portal_comment_out(
        comment,
        users.get(comment.author_id),
        ticket.requester_id,
        {u.id: u.display_name for u in users.values()},
    )


def resolve(ctx: Ctx) -> dict[str, Any]:
    """The requester marks the ticket resolved: it moves to the first done status."""
    from app.services.issues import apply_status, lock_issue, require_live
    from app.services.workflow import lock_project

    ticket, issue = ctx.resource
    assert ctx.project is not None
    db = ctx.db
    require_live(issue)
    # The project first, then the item: the order a board move and a status change use.
    # The other way round, the two could wait on each other until the database stopped one.
    project = lock_project(db, ctx.project.id)
    issue = lock_issue(db, issue)
    current = db.get(Status, issue.status_id)
    if current is not None and current.category == "done":
        raise AppError("conflict", message="This ticket is already resolved.")
    done = _first_status(db, project.id, "done")
    apply_status(db, ctx.settings, project, issue, done, ctx.actor.user_id, ctx.actor.display_name)
    issue.updated_at = utcnow()
    db.flush()
    return portal_ticket_out(db, project, ticket, issue)


def rate(ctx: Ctx, satisfaction: int, comment: str | None) -> dict[str, Any]:
    """Once the ticket is done, the requester rates it 1-5; they can change it later."""
    from app.services.issues import event

    ticket, issue = ctx.resource
    assert ctx.project is not None
    db = ctx.db
    status = db.get(Status, issue.status_id)
    if status is None or status.category != "done":
        raise AppError("conflict", message="You can rate a ticket once it is resolved.")
    text = clean(comment or "").strip()
    if len(text) > 1000:
        raise field_error("comment", "Use at most 1000 characters.")
    now = utcnow()
    ticket.satisfaction = satisfaction
    ticket.satisfaction_comment = text
    ticket.rated_at = now
    ticket.updated_at = now
    event(db, issue, ctx.actor.user_id, "field_changed", "satisfaction", None, satisfaction)
    db.flush()
    return portal_ticket_out(db, ctx.project, ticket, issue)


# --- the hourly SLA alert task --------------------------------------------------------------
def sla_breach_alerts(session: Session, settings: Settings) -> dict[str, Any]:
    """Tell the assignee (or every desk admin when nobody is assigned) and the desk's
    escalation contacts once per SLA target a live ticket has passed without being met. The
    dedupe key keeps each alert to a single notification per person, however often the task
    runs.

    Only targets missed in the last SLA_ALERT_DAYS are looked at. The alert for an older one
    went out long ago; without this limit every open ticket that ever missed a target was
    read and checked again each hour, for as long as it stayed open."""
    now = utcnow()
    since = now - timedelta(days=SLA_ALERT_DAYS)
    rows = session.execute(
        select(Ticket, Issue, Project)
        .join(Issue, Issue.id == Ticket.issue_id)
        .join(Project, Project.id == Ticket.project_id)
        .where(
            Issue.deleted_at.is_(None),
            Project.is_archived.is_(False),
            Issue.resolved_at.is_(None),
            or_(
                and_(
                    Ticket.first_responded_at.is_(None),
                    Ticket.first_response_due_at < now,
                    Ticket.first_response_due_at >= since,
                ),
                and_(Ticket.resolution_due_at < now, Ticket.resolution_due_at >= since),
            ),
        )
    ).all()
    client_rows = clients.by_id(session, [ticket.client_id for ticket, _, _ in rows])
    contacts: dict[uuid.UUID, list[uuid.UUID]] = {}
    project_ids = {project.id for _, _, project in rows}
    if project_ids:
        for contact in session.scalars(
            select(EscalationContact).where(EscalationContact.project_id.in_(project_ids))
        ):
            contacts.setdefault(contact.project_id, []).append(contact.user_id)
    sent = 0
    admins: dict[uuid.UUID, list[uuid.UUID]] = {}
    for ticket, issue, project in rows:
        if issue.assignee_id is None and project.id not in admins:
            admins[project.id] = desk_admins(session, project.id)
        recipients: list[uuid.UUID | None] = (
            [issue.assignee_id] if issue.assignee_id else list(admins[project.id])
        )
        # Escalation contacts hear about every missed target on their desk. notify() sends once
        # per person, and the dedupe key keeps it to once per target.
        recipients.extend(contacts.get(project.id, []))
        client = client_rows.get(ticket.client_id) if ticket.client_id else None
        targets: list[tuple[str, datetime]] = []
        if (
            ticket.first_response_due_at is not None
            and ticket.first_responded_at is None
            and since <= ticket.first_response_due_at < now
        ):
            targets.append(("first_response", ticket.first_response_due_at))
        if ticket.resolution_due_at is not None and since <= ticket.resolution_due_at < now:
            targets.append(("resolution", ticket.resolution_due_at))
        for name, due in targets:
            sent += notify(
                session,
                settings,
                kind="sla_breached",
                recipients=recipients,
                actor_id=None,
                project_id=project.id,
                issue_id=issue.id,
                payload={
                    "issue_key": _key(project, issue),
                    "title": issue.title,
                    "issue_title": issue.title,
                    "target": name,
                    "due_at": iso(due),
                    "level": ticket.level,
                    "client_name": client.name if client else None,
                },
                dedupe_key=f"sla:{issue.id}:{name}",
            )
    return {"tickets": len(rows), "notified": sent}
