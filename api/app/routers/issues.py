"""/api/v1/projects/{key}/issues, /api/v1/issues/{issue_key}, statuses, labels, templates."""

from __future__ import annotations

import uuid
from datetime import date
from typing import Any, Literal

from fastapi import APIRouter, Query, Response
from fastapi.encoders import jsonable_encoder
from fastapi.responses import JSONResponse
from pydantic import BaseModel, Field

from app.authz import Ctx, require
from app.core.errors import CATALOGUE, error_body
from app.core.markdown import mentioned_user_ids, render
from app.services import issues as service
from app.services import workflow
from app.services.common import users_by_id
from app.templates import for_project

router = APIRouter(tags=["issues"])

IssueType = Literal["task", "bug", "story", "epic"]
Category = Literal["todo", "in_progress", "done"]


class Recurrence(BaseModel):
    unit: Literal["day", "week", "month"]
    interval: int = Field(default=1, ge=1, le=365)
    remaining: int | None = Field(default=None, ge=1, le=999)


class IssueIn(BaseModel):
    title: str = Field(max_length=1000)
    description_md: str = Field(default="", max_length=200_000)
    type: IssueType | None = None
    template_key: str | None = Field(default=None, max_length=40)
    status_id: uuid.UUID | None = None
    priority: int | None = Field(default=None, ge=1, le=5)
    assignee_id: uuid.UUID | None = None
    due_date: date | None = None
    story_points: int | None = Field(default=None, ge=0, le=999)
    parent_id: uuid.UUID | None = None
    sprint_id: uuid.UUID | None = None
    label_ids: list[uuid.UUID] = Field(default_factory=list, max_length=20)
    task_list_id: uuid.UUID | None = None
    parent_task_id: uuid.UUID | None = None
    start_date: date | None = None
    estimate_hours: float | None = Field(default=None, ge=0, le=9999)
    custom_fields: dict[str, Any] = Field(default_factory=dict, max_length=20)
    recurrence: Recurrence | None = None


class IssuePatch(BaseModel):
    title: str | None = Field(default=None, max_length=1000)
    title_base: str | None = Field(default=None, max_length=1000)
    description_md: str | None = Field(default=None, max_length=200_000)
    description_base_hash: str | None = Field(default=None, max_length=64)
    type: IssueType | None = None
    status_id: uuid.UUID | None = None
    priority: int | None = Field(default=None, ge=1, le=5)
    assignee_id: uuid.UUID | None = None
    due_date: date | None = None
    story_points: int | None = Field(default=None, ge=0, le=999)
    parent_id: uuid.UUID | None = None
    sprint_id: uuid.UUID | None = None
    label_ids: list[uuid.UUID] | None = Field(default=None, max_length=20)
    task_list_id: uuid.UUID | None = None
    parent_task_id: uuid.UUID | None = None
    start_date: date | None = None
    estimate_hours: float | None = Field(default=None, ge=0, le=9999)
    custom_fields: dict[str, Any] | None = Field(default=None, max_length=20)
    recurrence: Recurrence | None = None


class StatusIn(BaseModel):
    name: str = Field(max_length=80)
    category: Category


class StatusPatch(BaseModel):
    name: str | None = Field(default=None, max_length=80)
    category: Category | None = None


class StatusOrder(BaseModel):
    status_ids: list[uuid.UUID] = Field(max_length=50)


class LabelIn(BaseModel):
    name: str = Field(max_length=80)
    color: str | None = Field(default=None, max_length=20)


class LabelPatch(BaseModel):
    name: str | None = Field(default=None, max_length=80)
    color: str | None = Field(default=None, max_length=20)


def list_filters(
    ctx: Ctx,
    status: list[uuid.UUID],
    category: list[Category],
    assignee: str | None,
    label: list[uuid.UUID],
    type_: list[IssueType],
    priority: list[int],
    due_from: date | None,
    due_to: date | None,
    parent: str | None,
    sprint: str | None,
    open_only: bool,
    task_list: uuid.UUID | None = None,
    phase: uuid.UUID | None = None,
) -> service.IssueFilters:
    parent_id = None
    if parent:
        parent_issue = service.issue_by_key(ctx.db, ctx.actor, parent)
        parent_id = parent_issue.id
    return service.IssueFilters(
        project_id=ctx.project.id if ctx.project else None,
        status_ids=status,
        categories=list(category),
        assignee=assignee,
        label_ids=label,
        types=list(type_),
        priorities=priority,
        due_from=due_from,
        due_to=due_to,
        parent_id=parent_id,
        sprint=sprint,
        not_done=open_only,
        task_list_id=task_list,
        phase_id=phase,
    )


@router.get("/projects/{key}/issues")
def list_issues(
    key: str,
    status: list[uuid.UUID] = Query(default=[]),  # noqa: B008
    category: list[Category] = Query(default=[]),  # noqa: B008
    assignee: str | None = None,
    label: list[uuid.UUID] = Query(default=[]),  # noqa: B008
    type: list[IssueType] = Query(default=[]),  # noqa: B008
    priority: list[int] = Query(default=[]),  # noqa: B008
    due_from: date | None = None,
    due_to: date | None = None,
    parent: str | None = None,
    sprint: str | None = None,
    open_only: bool = False,
    task_list: uuid.UUID | None = None,
    phase: uuid.UUID | None = None,
    sort: str = "updated",
    cursor: str | None = None,
    limit: int = Query(default=50, ge=1, le=200),
    ctx: Ctx = require("issues.list"),
) -> dict[str, Any]:
    filters = list_filters(
        ctx,
        status,
        category,
        assignee,
        label,
        type,
        priority,
        due_from,
        due_to,
        parent,
        sprint,
        open_only,
        task_list,
        phase,
    )
    return service.list_issues(ctx.db, ctx.actor, filters, sort=sort, cursor=cursor, limit=limit)


@router.post("/projects/{key}/issues", status_code=201)
def create_issue(key: str, body: IssueIn, ctx: Ctx = require("issues.create")) -> dict[str, Any]:
    issue = service.create_issue(ctx, body.model_dump())
    return service.issue_detail(ctx.db, issue, ctx.actor)


@router.get("/issues/{issue_key}")
def get_issue(issue_key: str, ctx: Ctx = require("issue.read")) -> dict[str, Any]:
    out = service.issue_detail(ctx.db, ctx.resource, ctx.actor)
    out["role"] = ctx.role
    return out


@router.patch("/issues/{issue_key}", response_model=None)
def update_issue(
    issue_key: str, body: IssuePatch, ctx: Ctx = require("issue.update")
) -> dict[str, Any] | JSONResponse:
    issue, conflicts = service.update_issue(ctx, body.model_dump(exclude_unset=True))
    detail = service.issue_detail(ctx.db, issue, ctx.actor)
    if conflicts:
        # Everything else was saved; only the conflicting fields were not (architecture.md 8).
        spec = CATALOGUE["edit_conflict"]
        body_out = error_body(
            "edit_conflict", spec.message, {"conflicts": conflicts, "issue": detail}
        )
        return JSONResponse(jsonable_encoder(body_out), status_code=409)
    return detail


@router.delete("/issues/{issue_key}")
def delete_issue(issue_key: str, ctx: Ctx = require("issue.delete")) -> dict[str, Any]:
    return service.issue_detail(ctx.db, service.set_deleted(ctx, True))


@router.post("/issues/{issue_key}/restore")
def restore_issue(issue_key: str, ctx: Ctx = require("issue.restore")) -> dict[str, Any]:
    return service.issue_detail(ctx.db, service.set_deleted(ctx, False))


@router.get("/issues/{issue_key}/history")
def issue_history(issue_key: str, ctx: Ctx = require("issue.history")) -> list[Any]:
    return service.history(ctx.db, ctx.resource)


# --- statuses ---------------------------------------------------------------------------
@router.get("/projects/{key}/statuses")
def list_statuses(key: str, ctx: Ctx = require("statuses.list")) -> list[Any]:
    assert ctx.project is not None
    return workflow.list_statuses(ctx.db, ctx.project.id, counts=True)


@router.post("/projects/{key}/statuses", status_code=201)
def create_status(
    key: str, body: StatusIn, ctx: Ctx = require("statuses.create")
) -> dict[str, Any]:
    return workflow.create_status(ctx, body.name, body.category)


@router.put("/projects/{key}/statuses/order")
def reorder_statuses(
    key: str, body: StatusOrder, ctx: Ctx = require("statuses.reorder")
) -> list[Any]:
    return workflow.reorder_statuses(ctx, body.status_ids)


@router.patch("/projects/{key}/statuses/{status_id}")
def update_status(
    key: str, status_id: uuid.UUID, body: StatusPatch, ctx: Ctx = require("statuses.update")
) -> dict[str, Any]:
    return workflow.update_status(ctx, body.model_dump(exclude_unset=True))


@router.delete("/projects/{key}/statuses/{status_id}", status_code=204)
def delete_status(
    key: str,
    status_id: uuid.UUID,
    move_to: uuid.UUID | None = None,
    ctx: Ctx = require("statuses.delete"),
) -> Response:
    workflow.delete_status(ctx, move_to)
    return Response(status_code=204)


# --- labels -----------------------------------------------------------------------------
@router.get("/projects/{key}/labels")
def list_labels(key: str, ctx: Ctx = require("labels.list")) -> list[Any]:
    assert ctx.project is not None
    return workflow.list_labels(ctx.db, ctx.project.id)


@router.post("/projects/{key}/labels", status_code=201)
def create_label(key: str, body: LabelIn, ctx: Ctx = require("labels.create")) -> dict[str, Any]:
    return workflow.create_label(ctx, body.name, body.color)


@router.patch("/projects/{key}/labels/{label_id}")
def update_label(
    key: str, label_id: uuid.UUID, body: LabelPatch, ctx: Ctx = require("labels.update")
) -> dict[str, Any]:
    return workflow.update_label(ctx, body.model_dump(exclude_unset=True))


@router.delete("/projects/{key}/labels/{label_id}", status_code=204)
def delete_label(key: str, label_id: uuid.UUID, ctx: Ctx = require("labels.delete")) -> Response:
    workflow.delete_label(ctx)
    return Response(status_code=204)


# --- templates --------------------------------------------------------------------------
@router.get("/templates")
def templates(project: str = "", ctx: Ctx = require("templates.list")) -> list[Any]:
    return [
        {"key": t.key, "name": t.name, "summary": t.summary, "type": t.type, "body": t.body}
        for t in for_project(project.upper())
    ]


class PreviewIn(BaseModel):
    text: str = Field(max_length=200_000)


@router.post("/markdown/preview")
def preview(body: PreviewIn, ctx: Ctx = require("markdown.preview")) -> dict[str, str]:
    """The editor's Preview tab: the same rendering and sanitising as saved text."""
    names = users_by_id(ctx.db, set(mentioned_user_ids(body.text)))
    return {"html": render(body.text, {u.id: u.display_name for u in names.values()})}
