"""/api/v1/search, /api/v1/my-work, /api/v1/calendar, /api/v1/saved-filters."""

from __future__ import annotations

import uuid
from datetime import date
from typing import Any, Literal

from fastapi import APIRouter, Query, Response
from pydantic import BaseModel, Field

from app.authz import Ctx, require
from app.services import search as service
from app.services.common import local_today
from app.services.issues import IssueFilters

router = APIRouter(tags=["search"])

Category = Literal["todo", "in_progress", "done"]
IssueType = Literal["task", "bug", "story", "epic"]


class SavedIn(BaseModel):
    name: str = Field(max_length=200)
    query: dict[str, Any]


class SavedPatch(BaseModel):
    name: str | None = Field(default=None, max_length=200)
    query: dict[str, Any] | None = None


def _filters(
    ctx: Ctx,
    project: str | None,
    status: list[uuid.UUID],
    category: list[Category],
    assignee: str | None,
    label: list[uuid.UUID],
    type_: list[IssueType],
    priority: list[int],
    due_from: date | None,
    due_to: date | None,
    open_only: bool,
) -> IssueFilters:
    project_id = service.project_by_key(ctx.db, ctx.actor, project).id if project else None
    return IssueFilters(
        project_id=project_id,
        status_ids=status,
        categories=list(category),
        assignee=assignee,
        label_ids=label,
        types=list(type_),
        priorities=priority,
        due_from=due_from,
        due_to=due_to,
        not_done=open_only,
    )


@router.get("/search")
def search(
    q: str = Query(default="", max_length=500),
    project: str | None = None,
    status: list[uuid.UUID] = Query(default=[]),  # noqa: B008
    category: list[Category] = Query(default=[]),  # noqa: B008
    assignee: str | None = None,
    label: list[uuid.UUID] = Query(default=[]),  # noqa: B008
    type: list[IssueType] = Query(default=[]),  # noqa: B008
    priority: list[int] = Query(default=[]),  # noqa: B008
    due_from: date | None = None,
    due_to: date | None = None,
    open_only: bool = False,
    sort: str = "updated",
    cursor: str | None = None,
    limit: int = Query(default=50, ge=1, le=200),
    ctx: Ctx = require("search.run"),
) -> dict[str, Any]:
    filters = _filters(
        ctx, project, status, category, assignee, label, type, priority, due_from, due_to, open_only
    )
    return service.search(ctx.db, ctx.actor, q, filters, sort=sort, cursor=cursor, limit=limit)


@router.get("/my-work")
def my_work(ctx: Ctx = require("mywork.read")) -> dict[str, Any]:
    return service.my_work(ctx.db, ctx.actor, local_today(ctx.settings.tz))


@router.get("/calendar")
def calendar(
    start: date = Query(alias="from"),  # noqa: B008
    end: date = Query(alias="to"),  # noqa: B008
    project: str | None = None,
    assignee: str | None = None,
    open_only: bool = False,
    ctx: Ctx = require("mywork.read"),
) -> list[Any]:
    filters = _filters(ctx, project, [], [], assignee, [], [], [], None, None, open_only)
    return service.calendar(ctx.db, ctx.actor, start, end, filters)


@router.get("/saved-filters")
def list_saved(ctx: Ctx = require("saved_filters.list")) -> list[Any]:
    return service.list_saved(ctx.db, ctx.actor)


@router.post("/saved-filters", status_code=201)
def create_saved(body: SavedIn, ctx: Ctx = require("saved_filters.create")) -> dict[str, Any]:
    return service.create_saved(ctx.db, ctx.actor, body.name, body.query)


@router.patch("/saved-filters/{filter_id}")
def update_saved(
    filter_id: uuid.UUID, body: SavedPatch, ctx: Ctx = require("saved_filters.update")
) -> dict[str, Any]:
    return service.update_saved(ctx.db, ctx.actor, filter_id, body.name, body.query)


@router.delete("/saved-filters/{filter_id}", status_code=204)
def delete_saved(filter_id: uuid.UUID, ctx: Ctx = require("saved_filters.delete")) -> Response:
    service.delete_saved(ctx.db, ctx.actor, filter_id)
    return Response(status_code=204)
