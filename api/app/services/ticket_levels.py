"""Support levels (docs/support-operations.md, 2-4): SLA targets per level on a desk, the due
times they give a ticket, escalation contacts, and the agent's client/level change."""

from __future__ import annotations

import uuid
from dataclasses import dataclass
from datetime import datetime, timedelta
from typing import Any

from sqlalchemy import delete, exists, func, or_, select
from sqlalchemy.orm import Session

from app.authz import Ctx
from app.core.errors import AppError
from app.models import (
    EscalationContact,
    Issue,
    ProjectMember,
    RequestType,
    SupportLevel,
    Ticket,
    User,
)
from app.models.support import LEVELS
from app.services import clients
from app.services.common import field_error, user_brief, utcnow


@dataclass(frozen=True)
class ClientFilter:
    """A `client_id` filter: one client, or `none` for no client."""

    id: uuid.UUID | None
    no_client: bool

    @classmethod
    def parse(cls, raw: str | None, name: str = "client_id") -> ClientFilter | None:
        """The query parameter: a uuid, `none`, or absent (None)."""
        if not raw:
            return None
        if raw == "none":
            return cls(None, True)
        try:
            return cls(uuid.UUID(raw), False)
        except ValueError as exc:
            raise field_error(name, "Input should be a valid UUID or 'none'") from exc

    def matches(self, client_id: uuid.UUID | None) -> bool:
        return client_id is None if self.no_client else client_id == self.id

    def condition(self, column: Any) -> Any:
        return column.is_(None) if self.no_client else column == self.id


def check_level(value: str | None, field: str) -> str:
    if value not in LEVELS:
        raise field_error(field, "Choose L1, L2 or L3.")
    return value


def levels_out(db: Session, project_id: uuid.UUID) -> list[dict[str, Any]]:
    rows = {
        row.level: row
        for row in db.scalars(select(SupportLevel).where(SupportLevel.project_id == project_id))
    }
    result = []
    for level in LEVELS:
        row = rows.get(level)
        result.append(
            {
                "level": level,
                "first_response_hours": row.first_response_hours if row else None,
                "resolution_hours": row.resolution_hours if row else None,
            }
        )
    return result


def escalation_contacts_out(db: Session, project_id: uuid.UUID) -> list[dict[str, Any] | None]:
    users = db.scalars(
        select(User)
        .join(EscalationContact, EscalationContact.user_id == User.id)
        .where(EscalationContact.project_id == project_id)
        .order_by(func.lower(User.display_name), User.id)
    )
    return [user_brief(u) for u in users]


def set_levels(db: Session, project_id: uuid.UUID, levels: list[dict[str, Any]]) -> None:
    """Each level given replaces that level's row."""
    seen: set[str] = set()
    for index, item in enumerate(levels):
        level = check_level(item.get("level"), f"levels.{index}.level")
        if level in seen:
            raise field_error(f"levels.{index}.level", "Give each level once.")
        seen.add(level)
    existing = {
        row.level: row
        for row in db.scalars(select(SupportLevel).where(SupportLevel.project_id == project_id))
    }
    now = utcnow()
    for item in levels:
        row = existing.get(item["level"])
        if row is None:
            db.add(
                SupportLevel(
                    project_id=project_id,
                    level=item["level"],
                    first_response_hours=item.get("first_response_hours"),
                    resolution_hours=item.get("resolution_hours"),
                )
            )
        else:
            row.first_response_hours = item.get("first_response_hours")
            row.resolution_hours = item.get("resolution_hours")
            row.updated_at = now


def set_escalation_contacts(db: Session, project_id: uuid.UUID, user_ids: list[uuid.UUID]) -> int:
    """Replaces the desk's escalation contacts. Each must be an active staff member of the
    project, or a global admin. Returns how many there are now."""
    wanted = list(dict.fromkeys(user_ids))
    member = exists().where(
        ProjectMember.project_id == project_id, ProjectMember.user_id == User.id
    )
    allowed = (
        set(
            db.scalars(
                select(User.id).where(
                    User.id.in_(wanted),
                    User.is_active.is_(True),
                    User.account_type == "staff",
                    or_(User.is_admin.is_(True), member),
                )
            )
        )
        if wanted
        else set()
    )
    if len(allowed) != len(wanted):
        raise field_error(
            "escalation_user_ids", "Choose people who work on this desk, or Planwise admins."
        )
    db.execute(
        delete(EscalationContact).where(
            EscalationContact.project_id == project_id,
            EscalationContact.user_id.not_in(wanted),
        )
    )
    kept = set(
        db.scalars(
            select(EscalationContact.user_id).where(EscalationContact.project_id == project_id)
        )
    )
    for user_id in wanted:
        if user_id not in kept:
            db.add(EscalationContact(project_id=project_id, user_id=user_id))
    return len(wanted)


def due_times(
    db: Session,
    project_id: uuid.UUID,
    request_type: RequestType | None,
    level: str,
    created_at: datetime,
) -> tuple[datetime | None, datetime | None]:
    """The due times of a ticket at a level: each target from the level's hours when they are
    set, else from the request type's hours, else none; counted from `created_at`."""
    row = db.get(SupportLevel, (project_id, level))
    first_response = row.first_response_hours if row else None
    if first_response is None and request_type is not None:
        first_response = request_type.first_response_hours
    resolution = row.resolution_hours if row else None
    if resolution is None and request_type is not None:
        resolution = request_type.resolution_hours
    return (
        created_at + timedelta(hours=first_response) if first_response is not None else None,
        created_at + timedelta(hours=resolution) if resolution is not None else None,
    )


def update_ticket(ctx: Ctx, changes: dict[str, Any]) -> dict[str, Any]:
    """PATCH /issues/{issue_key}/ticket: an agent changes the ticket's client or level."""
    from app.services.issues import event, require_live
    from app.services.tickets import tickets_out

    db = ctx.db
    issue: Issue = ctx.resource
    require_live(issue)
    ticket = db.get(Ticket, issue.id)
    if ticket is None:
        raise AppError("not_found", message="This issue is not a ticket.")
    now = utcnow()
    changed = False
    if "client_id" in changes:
        client_id = clients.check(db, changes["client_id"])
        if client_id != ticket.client_id:
            names = clients.by_id(db, [ticket.client_id, client_id])
            before = names.get(ticket.client_id) if ticket.client_id else None
            after = names.get(client_id) if client_id else None
            event(
                db,
                issue,
                ctx.actor.user_id,
                "field_changed",
                "client",
                before.name if before else None,
                after.name if after else None,
            )
            ticket.client_id = client_id
            changed = True
    if "level" in changes:
        level = check_level(changes["level"], "level")
        if level != ticket.level:
            event(db, issue, ctx.actor.user_id, "field_changed", "level", ticket.level, level)
            ticket.level = level
            request_type = (
                db.get(RequestType, ticket.request_type_id) if ticket.request_type_id else None
            )
            first_response, resolution = due_times(
                db, ticket.project_id, request_type, level, ticket.created_at
            )
            # A target that is already met keeps its due time.
            if ticket.first_responded_at is None:
                ticket.first_response_due_at = first_response
            if issue.resolved_at is None:
                ticket.resolution_due_at = resolution
            changed = True
    if changed:
        ticket.updated_at = now
        issue.updated_at = now
    db.flush()
    return tickets_out(db, [(ticket, issue)])[issue.id]
