"""/api/v1: the service desk, agent side (docs/ticketing.md): settings, request types, queue."""

from __future__ import annotations

import uuid
from typing import Any, Literal

from fastapi import APIRouter, Query, Response
from pydantic import BaseModel, Field

from app.authz import Ctx, require
from app.services import tickets as service
from app.services.ticket_levels import ClientFilter

router = APIRouter(tags=["service desk"])

QueueView = Literal["open", "unassigned", "mine", "breached", "waiting_on_requester", "resolved"]
Level = Literal["L1", "L2", "L3"]


class LevelIn(BaseModel):
    """One level's SLA targets on a desk (docs/support-operations.md, 2)."""

    level: str | None = Field(default=None, max_length=10)
    first_response_hours: int | None = Field(default=None, ge=1, le=8760)
    resolution_hours: int | None = Field(default=None, ge=1, le=8760)


class ServiceDeskPatch(BaseModel):
    enabled: bool | None = None
    portal_intro: str | None = Field(default=None, max_length=20_000)
    levels: list[LevelIn] | None = Field(default=None, max_length=10)
    escalation_user_ids: list[uuid.UUID] | None = Field(default=None, max_length=200)


class RequestTypeIn(BaseModel):
    name: str | None = Field(default=None, max_length=200)
    description: str | None = Field(default=None, max_length=2000)
    form_hint: str | None = Field(default=None, max_length=10_000)
    default_priority: int | None = Field(default=None, ge=1, le=5)
    first_response_hours: int | None = Field(default=None, ge=1, le=8760)
    resolution_hours: int | None = Field(default=None, ge=1, le=8760)
    default_assignee_id: uuid.UUID | None = None
    position: int | None = Field(default=None, ge=0, le=10_000)
    is_active: bool | None = None
    default_level: str | None = Field(default=None, max_length=10)


@router.get("/projects/{key}/service-desk")
def get_service_desk(key: str, ctx: Ctx = require("service_desk.read")) -> dict[str, Any]:
    assert ctx.project is not None
    return service.service_desk_out(ctx.db, ctx.project)


@router.patch("/projects/{key}/service-desk")
def update_service_desk(
    key: str, body: ServiceDeskPatch, ctx: Ctx = require("service_desk.update")
) -> dict[str, Any]:
    return service.update_service_desk(ctx, body.model_dump(exclude_unset=True))


@router.post("/projects/{key}/request-types", status_code=201)
def create_request_type(
    key: str, body: RequestTypeIn, ctx: Ctx = require("request_types.create")
) -> dict[str, Any]:
    return service.create_request_type(ctx, body.model_dump(exclude_unset=True))


@router.patch("/projects/{key}/request-types/{request_type_id}")
def update_request_type(
    key: str,
    request_type_id: uuid.UUID,
    body: RequestTypeIn,
    ctx: Ctx = require("request_types.update"),
) -> dict[str, Any]:
    return service.update_request_type(ctx, body.model_dump(exclude_unset=True))


@router.delete("/projects/{key}/request-types/{request_type_id}", status_code=204)
def delete_request_type(
    key: str, request_type_id: uuid.UUID, ctx: Ctx = require("request_types.delete")
) -> Response:
    service.deactivate_request_type(ctx)
    return Response(status_code=204)


@router.get("/projects/{key}/queue")
def get_queue(
    key: str,
    view: QueueView = "open",
    request_type_id: uuid.UUID | None = None,
    cursor: str | None = Query(default=None, max_length=200),
    limit: int = Query(default=50, ge=1, le=200),
    client_id: str | None = Query(default=None, max_length=100),
    level: Level | None = None,
    ctx: Ctx = require("queue.read"),
) -> dict[str, Any]:
    client = ClientFilter.parse(client_id)
    return service.queue(ctx, view, request_type_id, cursor, limit, client, level)
