"""/api/v1: shared events and reminders on the project calendar (F-03)."""

from __future__ import annotations

import uuid
from datetime import date
from typing import Any, Literal

from fastapi import APIRouter, Query, Response
from pydantic import BaseModel, Field

from app.authz import Ctx, require
from app.services import calendar_events as service
from app.services.common import TimeOfDay

router = APIRouter(tags=["calendar"])


class EventIn(BaseModel):
    kind: Literal["event", "reminder"] = "event"
    title: str = Field(max_length=400)
    on_date: date
    at_time: TimeOfDay | None = None
    end_time: TimeOfDay | None = None
    note: str = Field(default="", max_length=4000)


class EventPatch(BaseModel):
    kind: Literal["event", "reminder"] | None = None
    title: str | None = Field(default=None, max_length=400)
    on_date: date | None = None
    at_time: TimeOfDay | None = None
    end_time: TimeOfDay | None = None
    note: str | None = Field(default=None, max_length=4000)


@router.get("/calendar/events")
def list_events(
    start: date = Query(alias="from"),  # noqa: B008
    end: date = Query(alias="to"),  # noqa: B008
    project: str | None = Query(default=None, max_length=10),
    ctx: Ctx = require("mywork.read"),
) -> list[Any]:
    return service.list_events(ctx.db, ctx.actor, start, end, project)


@router.post("/projects/{key}/events", status_code=201)
def create_event(key: str, body: EventIn, ctx: Ctx = require("events.create")) -> dict[str, Any]:
    return service.create_event(ctx, body.model_dump())


@router.patch("/projects/{key}/events/{event_id}")
def update_event(
    key: str, event_id: uuid.UUID, body: EventPatch, ctx: Ctx = require("events.update")
) -> dict[str, Any]:
    fields = body.model_dump(exclude_unset=True)
    for name in ("kind", "title", "on_date", "note"):  # these can't be cleared
        if name in fields and fields[name] is None:
            del fields[name]
    return service.update_event(ctx, fields)


@router.delete("/projects/{key}/events/{event_id}", status_code=204)
def delete_event(key: str, event_id: uuid.UUID, ctx: Ctx = require("events.delete")) -> Response:
    service.delete_event(ctx)
    return Response(status_code=204)
