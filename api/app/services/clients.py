"""Clients: the companies the team supports (docs/support-operations.md, 1).

A requester, a project and a ticket can each belong to one client.
"""

from __future__ import annotations

import uuid
from collections.abc import Iterable, Sequence
from typing import Any

from sqlalchemy import func, select
from sqlalchemy.orm import Session

from app.authz import Ctx
from app.core.errors import AppError
from app.core.text import clean_line
from app.models import Client, Issue, Project, Ticket, User
from app.services.common import audit, field_error, utcnow

MAX_NAME = 120


def brief(client: Client | None) -> dict[str, Any] | None:
    """{id, name}, or None."""
    return {"id": client.id, "name": client.name} if client is not None else None


def by_id(db: Session, ids: Iterable[uuid.UUID | None]) -> dict[uuid.UUID, Client]:
    wanted = {i for i in ids if i is not None}
    if not wanted:
        return {}
    return {c.id: c for c in db.scalars(select(Client).where(Client.id.in_(wanted)))}


def brief_of(db: Session, client_id: uuid.UUID | None) -> dict[str, Any] | None:
    return brief(db.get(Client, client_id)) if client_id is not None else None


def check(db: Session, client_id: uuid.UUID | None, field: str = "client_id") -> uuid.UUID | None:
    """The client id from a request body: None clears it, an unknown id is a 422 on the field.
    Inactive clients can still be chosen."""
    if client_id is None:
        return None
    if db.get(Client, client_id) is None:
        raise field_error(field, "Choose one of the clients.")
    return client_id


def list_active(db: Session) -> list[dict[str, Any]]:
    """Active clients for pickers, by name."""
    rows = db.scalars(
        select(Client)
        .where(Client.is_active.is_(True))
        .order_by(func.lower(Client.name), Client.id)
    )
    return [{"id": c.id, "name": c.name} for c in rows]


def _admin_rows(db: Session, clients: Sequence[Client]) -> list[dict[str, Any]]:
    ids = [c.id for c in clients]
    users = dict(
        db.execute(
            select(User.client_id, func.count())
            .where(User.client_id.in_(ids))
            .group_by(User.client_id)
        ).all()
    )
    projects = dict(
        db.execute(
            select(Project.client_id, func.count())
            .where(Project.client_id.in_(ids))
            .group_by(Project.client_id)
        ).all()
    )
    open_tickets = dict(
        db.execute(
            select(Ticket.client_id, func.count())
            .join(Issue, Issue.id == Ticket.issue_id)
            .where(
                Ticket.client_id.in_(ids),
                Issue.deleted_at.is_(None),
                Issue.resolved_at.is_(None),
            )
            .group_by(Ticket.client_id)
        ).all()
    )
    return [
        {
            "id": c.id,
            "name": c.name,
            "is_active": c.is_active,
            "user_count": int(users.get(c.id, 0)),
            "project_count": int(projects.get(c.id, 0)),
            "open_tickets": int(open_tickets.get(c.id, 0)),
        }
        for c in clients
    ]


def admin_list(db: Session) -> list[dict[str, Any]]:
    clients = db.scalars(select(Client).order_by(func.lower(Client.name), Client.id)).all()
    return _admin_rows(db, clients)


def _check_name(value: str | None) -> str:
    name = clean_line(value or "").strip()
    if not name:
        raise field_error("name", "Give the client a name.")
    if len(name) > MAX_NAME:
        raise field_error("name", f"Use at most {MAX_NAME} characters.")
    return name


def _check_unique(db: Session, name: str, own_id: uuid.UUID | None) -> None:
    query = select(Client.id).where(func.lower(Client.name) == name.lower())
    if own_id is not None:
        query = query.where(Client.id != own_id)
    if db.scalar(query) is not None:
        raise AppError("conflict", message="A client with this name already exists.")


def create(ctx: Ctx, data: dict[str, Any]) -> dict[str, Any]:
    db = ctx.db
    name = _check_name(data.get("name"))
    _check_unique(db, name, None)
    client = Client(name=name, is_active=True)
    db.add(client)
    db.flush()
    audit(
        db,
        ctx.actor.user_id,
        "client.created",
        target_type="client",
        target_id=client.id,
        ip=ctx.ip,
        details={"name": name},
    )
    db.flush()
    return _admin_rows(db, [client])[0]


def update(ctx: Ctx, client_id: uuid.UUID, changes: dict[str, Any]) -> dict[str, Any]:
    db = ctx.db
    client = db.get(Client, client_id)
    if client is None:
        raise AppError("not_found", message="We can't find that client.")
    changed: dict[str, Any] = {}
    if "name" in changes:
        name = _check_name(changes["name"])
        _check_unique(db, name, client.id)
        if name != client.name:
            changed["name"] = {"from": client.name, "to": name}
            client.name = name
    if "is_active" in changes:
        active = changes["is_active"]
        if active is None:
            raise field_error("is_active", "Choose true or false.")
        if active != client.is_active:
            changed["is_active"] = active
            client.is_active = active
    if changed:
        client.updated_at = utcnow()
        audit(
            db,
            ctx.actor.user_id,
            "client.updated",
            target_type="client",
            target_id=client.id,
            ip=ctx.ip,
            details=changed,
        )
    db.flush()
    return _admin_rows(db, [client])[0]
