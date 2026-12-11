"""/api/v1: support operations (docs/support-operations.md): clients, the agent's ticket
client/level change, the support overview, the SLA report and the time report. Staff only."""

from __future__ import annotations

import uuid
from datetime import date
from typing import Annotated, Any, Literal

from fastapi import APIRouter, Query
from pydantic import BaseModel, Field

from app.authz import Ctx, require
from app.services import clients, support
from app.services.common import MAX_OFFSET
from app.services.ticket_levels import ClientFilter, update_ticket

router = APIRouter(tags=["support"])

Level = Literal["L1", "L2", "L3"]
FromDate = Annotated[date | None, Query(alias="from")]


class ClientIn(BaseModel):
    name: str = Field(max_length=1000)


class ClientPatch(BaseModel):
    name: str | None = Field(default=None, max_length=1000)
    is_active: bool | None = None


class TicketPatch(BaseModel):
    client_id: uuid.UUID | None = None
    level: str | None = Field(default=None, max_length=10)


@router.get("/clients")
def list_clients(ctx: Ctx = require("clients.list")) -> list[Any]:
    return clients.list_active(ctx.db)


@router.get("/admin/clients")
def admin_clients(ctx: Ctx = require("admin.clients.list")) -> list[Any]:
    return clients.admin_list(ctx.db)


@router.post("/admin/clients", status_code=201)
def create_client(body: ClientIn, ctx: Ctx = require("admin.clients.create")) -> dict[str, Any]:
    return clients.create(ctx, body.model_dump())


@router.patch("/admin/clients/{client_id}")
def update_client(
    client_id: uuid.UUID, body: ClientPatch, ctx: Ctx = require("admin.clients.update")
) -> dict[str, Any]:
    return clients.update(ctx, client_id, body.model_dump(exclude_unset=True))


@router.patch("/issues/{issue_key}/ticket")
def patch_ticket(
    issue_key: str, body: TicketPatch, ctx: Ctx = require("ticket.update")
) -> dict[str, Any]:
    return update_ticket(ctx, body.model_dump(exclude_unset=True))


@router.get("/support/overview")
def overview(
    from_: FromDate = None,
    to: date | None = None,
    ctx: Ctx = require("support.overview"),
) -> dict[str, Any]:
    support.check_range(from_, to)
    return support.overview(ctx.db, ctx.settings, ctx.actor, from_, to)


@router.get("/support/desks")
def desks(ctx: Ctx = require("support.desks")) -> list[Any]:
    """Names for the support pages' desk pickers and links."""
    return support.desks(ctx.db, ctx.actor)


@router.get("/support/client-tickets")
def client_tickets(
    client_id: str = Query(min_length=1, max_length=100),
    limit: int = Query(default=support.CLIENT_TICKETS_PER_DESK, ge=1, le=100),
    ctx: Ctx = require("support.client_tickets"),
) -> dict[str, Any]:
    """One client's open tickets (or, with `none`, those without a client) on every desk the
    person can see. `limit` is per desk."""
    client = ClientFilter.parse(client_id)
    assert client is not None
    return support.client_tickets(ctx.db, ctx.actor, client, limit)


@router.get("/support/sla-report")
def sla_report(
    level: Level | None = None,
    client_id: str | None = Query(default=None, max_length=100),
    project_key: str | None = Query(default=None, max_length=10),
    from_: FromDate = None,
    to: date | None = None,
    limit: int = Query(default=support.SLA_ROWS, ge=1, le=support.MAX_SLA_ROWS),
    offset: int = Query(default=0, ge=0, le=MAX_OFFSET),
    ctx: Ctx = require("support.sla_report"),
) -> dict[str, Any]:
    """One page of the report: `limit` targets from `offset` on. `total` and `summary` count
    every target that matches the filters."""
    client = ClientFilter.parse(client_id)
    support.check_range(from_, to)
    return support.sla_report(
        ctx.db, ctx.settings, ctx.actor, level, client, project_key, from_, to, limit, offset
    )


# Not /reports/time: that is the Reports area's "time by person" report (routers/reports.py).
@router.get("/support/time-report")
def time_report(
    from_: Annotated[date, Query(alias="from")],
    to: date,
    user_id: uuid.UUID | None = None,
    client_id: str | None = Query(default=None, max_length=100),
    include_rows: bool = True,
    ctx: Ctx = require("support.time_report"),
) -> dict[str, Any]:
    """`include_rows=false` leaves `rows` out of the answer; the totals are the same."""
    client = ClientFilter.parse(client_id)
    return support.time_report(ctx.db, ctx.actor, from_, to, user_id, client, include_rows)
