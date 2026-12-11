"""The one policy layer (architecture.md 4.1).

`require("issue.update")` is a FastAPI dependency. It loads the resource through a lookup that
joins to its project, then the caller's membership:
  no membership              -> 404 (the same answer as "does not exist")
  role too low               -> 403
  capability missing         -> 403 (the optional Meetings and AI feature)
  archived project + write   -> 409 project_archived
Every denial is logged with its real reason.
"""

from __future__ import annotations

import logging
import uuid
from collections.abc import Callable, Iterator
from dataclasses import dataclass, field
from typing import Any

from fastapi import Depends, Request
from sqlalchemy import Select, select
from sqlalchemy.orm import Session

from app.authz.registry import ACTIONS, PORTAL_RESOURCES, PROJECT_RESOURCES, ROLE_RANK, Action
from app.core.errors import AppError
from app.core.session import Actor
from app.core.text import parse_issue_key, valid_ip
from app.db import Database
from app.models import (
    Attachment,
    CalendarEvent,
    Comment,
    CustomField,
    Issue,
    Label,
    Meeting,
    Page,
    Phase,
    Project,
    ProjectMember,
    RequestType,
    Sprint,
    Status,
    TaskList,
    Ticket,
    TimeLog,
    WorkflowRule,
)

logger = logging.getLogger("planwise.authz")


def get_db(request: Request) -> Iterator[Session]:
    """One transaction per request: committed after the endpoint returns, before the response."""
    database: Database = request.app.state.db
    session = database.session()
    try:
        yield session
        session.commit()
    except Exception:
        session.rollback()
        raise
    finally:
        session.close()


@dataclass
class Ctx:
    db: Session
    actor: Actor
    action: Action
    request: Request
    project: Project | None = None
    role: str | None = None
    resource: Any = None
    extra: dict[str, Any] = field(default_factory=dict)

    @property
    def ip(self) -> str | None:
        client = self.request.client
        return valid_ip(client.host if client else None)

    @property
    def settings(self) -> Any:
        return self.request.app.state.settings

    @property
    def is_project_admin(self) -> bool:
        return self.role == "admin"

    def deny(self, status: int, reason: str) -> AppError:
        return deny(self.actor, self.action.name, reason, status)


def deny(actor: Actor | None, action: str, reason: str, status: int) -> AppError:
    logger.info(
        "policy denial",
        extra={
            "action": action,
            "reason": reason,
            "user_id": str(actor.user_id) if actor else None,
        },
    )
    code = {403: "forbidden", 404: "not_found", 409: "project_archived"}[status]
    return AppError(code)


def visible_project_ids(actor: Actor) -> Select[tuple[uuid.UUID]]:
    """The projects a person may see. Every read query starts from this."""
    if actor.is_admin:
        return select(Project.id)
    return select(ProjectMember.project_id).where(ProjectMember.user_id == actor.user_id)


def requested_issue_ids(user_id: uuid.UUID) -> Select[tuple[uuid.UUID]]:
    """Issues of tickets the person raised (requesters see these without membership)."""
    return select(Ticket.issue_id).where(Ticket.requester_id == user_id)


def effective_role(db: Session, actor: Actor, project_id: uuid.UUID) -> str | None:
    if actor.is_admin:
        return "admin"
    return db.scalar(
        select(ProjectMember.role).where(
            ProjectMember.project_id == project_id, ProjectMember.user_id == actor.user_id
        )
    )


def _uuid(value: str | None) -> uuid.UUID | None:
    try:
        return uuid.UUID(str(value))
    except (TypeError, ValueError):
        return None


Lookup = Callable[[Session, dict[str, str], Actor], tuple[Project, Any] | None]


def _project(db: Session, params: dict[str, str], _actor: Actor) -> tuple[Project, Any] | None:
    project = db.scalar(select(Project).where(Project.key == params.get("key", "").upper()))
    return (project, None) if project else None


def _issue(db: Session, params: dict[str, str], _actor: Actor) -> tuple[Project, Any] | None:
    parsed = parse_issue_key(params.get("issue_key", ""))
    if parsed is None:
        return None
    row = db.execute(
        select(Project, Issue)
        .join(Issue, Issue.project_id == Project.id)
        .where(Project.key == parsed[0], Issue.number == parsed[1])
    ).first()
    return (row[0], row[1]) if row else None


def _comment(db: Session, params: dict[str, str], _actor: Actor) -> tuple[Project, Any] | None:
    comment_id = _uuid(params.get("comment_id"))
    if comment_id is None:
        return None
    row = db.execute(
        select(Project, Comment, Issue)
        .join(Issue, Issue.project_id == Project.id)
        .join(Comment, Comment.issue_id == Issue.id)
        .where(Comment.id == comment_id)
    ).first()
    return (row[0], (row[1], row[2])) if row else None


def _attachment(db: Session, params: dict[str, str], _actor: Actor) -> tuple[Project, Any] | None:
    attachment_id = _uuid(params.get("attachment_id"))
    if attachment_id is None:
        return None
    row = db.execute(
        select(Project, Attachment)
        .join(Attachment, Attachment.project_id == Project.id)
        .where(Attachment.id == attachment_id)
    ).first()
    return (row[0], row[1]) if row else None


def _child(model: Any, param: str) -> Lookup:
    def lookup(db: Session, params: dict[str, str], _actor: Actor) -> tuple[Project, Any] | None:
        child_id = _uuid(params.get(param))
        if child_id is None:
            return None
        row = db.execute(
            select(Project, model)
            .join(model, model.project_id == Project.id)
            .where(Project.key == params.get("key", "").upper(), model.id == child_id)
        ).first()
        return (row[0], row[1]) if row else None

    return lookup


# --- portal (requester side) ---------------------------------------------------------------
def _portal_desk(db: Session, params: dict[str, str], _actor: Actor) -> tuple[Project, Any] | None:
    project = db.scalar(
        select(Project).where(
            Project.key == params.get("key", "").upper(), Project.service_desk_enabled.is_(True)
        )
    )
    return (project, None) if project else None


def _portal_ticket(db: Session, params: dict[str, str], actor: Actor) -> tuple[Project, Any] | None:
    parsed = parse_issue_key(params.get("issue_key", ""))
    if parsed is None:
        return None
    row = db.execute(
        select(Project, Issue, Ticket)
        .join(Issue, Issue.project_id == Project.id)
        .join(Ticket, Ticket.issue_id == Issue.id)
        .where(
            Project.key == parsed[0],
            Issue.number == parsed[1],
            Ticket.requester_id == actor.user_id,
            Issue.deleted_at.is_(None),
        )
    ).first()
    return (row[0], (row[2], row[1])) if row else None


def _portal_attachment(
    db: Session, params: dict[str, str], actor: Actor
) -> tuple[Project, Any] | None:
    attachment_id = _uuid(params.get("attachment_id"))
    if attachment_id is None:
        return None
    row = db.execute(
        select(Project, Attachment)
        .join(Attachment, Attachment.project_id == Project.id)
        .where(Attachment.id == attachment_id, Project.service_desk_enabled.is_(True))
    ).first()
    if row is None or row[1].state == "deleted":
        return None
    project, attachment = row[0], row[1]
    if attachment.state == "staged":
        return (project, attachment) if attachment.uploaded_by == actor.user_id else None
    if attachment.issue_id is None:
        return None
    mine = db.scalar(
        select(Ticket.issue_id).where(
            Ticket.issue_id == attachment.issue_id, Ticket.requester_id == actor.user_id
        )
    )
    if mine is None:
        return None
    if attachment.comment_id is not None:
        visible = db.scalar(
            select(Comment.id).where(
                Comment.id == attachment.comment_id,
                Comment.is_internal.is_(False),
                Comment.deleted_at.is_(None),
            )
        )
        if visible is None:
            return None
    return project, attachment


LOOKUPS: dict[str, Lookup] = {
    "project": _project,
    "issue": _issue,
    "comment": _comment,
    "attachment": _attachment,
    "status": _child(Status, "status_id"),
    "label": _child(Label, "label_id"),
    "sprint": _child(Sprint, "sprint_id"),
    "phase": _child(Phase, "phase_id"),
    "task_list": _child(TaskList, "task_list_id"),
    "time_log": _child(TimeLog, "time_log_id"),
    "page": _child(Page, "page_id"),
    "field": _child(CustomField, "field_id"),
    "rule": _child(WorkflowRule, "rule_id"),
    "request_type": _child(RequestType, "request_type_id"),
    "portal_desk": _portal_desk,
    "portal_ticket": _portal_ticket,
    "portal_attachment": _portal_attachment,
    "meeting": _child(Meeting, "meeting_id"),
    "calendar_event": _child(CalendarEvent, "event_id"),
}


def authorize(db: Session, actor: Actor | None, action: Action, request: Request) -> Ctx:
    if actor is None:
        raise AppError("unauthenticated")
    ctx = Ctx(db=db, actor=actor, action=action, request=request)
    if actor.is_requester and not action.allow_requester:
        raise ctx.deny(403, "requester_account")
    if action.resource == "user":
        return ctx
    if action.resource == "global_admin":
        if not actor.is_admin:
            raise ctx.deny(403, "not_global_admin")
        return ctx
    assert action.resource in PROJECT_RESOURCES or action.resource in PORTAL_RESOURCES
    found = LOOKUPS[action.resource](db, dict(request.path_params), actor)
    if found is None:
        raise ctx.deny(404, "missing")
    project, resource = found
    if action.resource in PORTAL_RESOURCES:
        # Portal resources are open to their requester; membership plays no part.
        if action.write and project.is_archived and not action.allow_archived:
            raise ctx.deny(409, "archived")
        ctx.project, ctx.resource = project, resource
        ctx.role = effective_role(db, actor, project.id)
        return ctx
    role = effective_role(db, actor, project.id)
    if role is None:
        raise ctx.deny(404, "not_member")
    assert action.min_role is not None
    if ROLE_RANK[role] < ROLE_RANK[action.min_role]:
        raise ctx.deny(403, "role_too_low")
    if action.capability == "ai" and not (actor.is_admin or actor.ai_access):
        raise ctx.deny(403, "no_ai_access")
    if action.write and project.is_archived and not action.allow_archived:
        raise ctx.deny(409, "archived")
    ctx.project, ctx.role, ctx.resource = project, role, resource
    return ctx


def require(name: str) -> Any:
    action = ACTIONS[name]

    def dependency(request: Request, db: Session = Depends(get_db, scope="function")) -> Ctx:
        return authorize(db, getattr(request.state, "actor", None), action, request)

    dependency.__name__ = "require_" + name.replace(".", "_")
    dependency.planwise_action = action  # type: ignore[attr-defined]  # read by the route walk
    return Depends(dependency, scope="function")
