"""/api/v1: sprints, project stats, CSV exports, adoption."""

from __future__ import annotations

import uuid
from datetime import date
from typing import Any

from fastapi import APIRouter, Request, Response
from fastapi.responses import StreamingResponse
from pydantic import BaseModel, Field

from app.authz import Ctx, require
from app.services import reports
from app.services import sprints as sprint_service
from app.services.common import audit, utcnow

router = APIRouter(tags=["reports"])


class SprintIn(BaseModel):
    name: str = Field(max_length=200)
    goal: str = Field(default="", max_length=2000)
    start_date: date | None = None
    end_date: date | None = None


class SprintPatch(BaseModel):
    name: str | None = Field(default=None, max_length=200)
    goal: str | None = Field(default=None, max_length=2000)
    start_date: date | None = None
    end_date: date | None = None


class CompleteIn(BaseModel):
    carry_to: uuid.UUID | None = None


@router.get("/projects/{key}/sprints")
def list_sprints(key: str, ctx: Ctx = require("sprints.list")) -> list[Any]:
    assert ctx.project is not None
    return sprint_service.list_sprints(ctx.db, ctx.project.id)


@router.post("/projects/{key}/sprints", status_code=201)
def create_sprint(key: str, body: SprintIn, ctx: Ctx = require("sprints.create")) -> dict[str, Any]:
    return sprint_service.create_sprint(ctx, body.model_dump())


@router.patch("/projects/{key}/sprints/{sprint_id}")
def update_sprint(
    key: str, sprint_id: uuid.UUID, body: SprintPatch, ctx: Ctx = require("sprints.update")
) -> dict[str, Any]:
    return sprint_service.update_sprint(ctx, body.model_dump(exclude_unset=True))


@router.post("/projects/{key}/sprints/{sprint_id}/start")
def start_sprint(
    key: str, sprint_id: uuid.UUID, ctx: Ctx = require("sprints.start")
) -> dict[str, Any]:
    return sprint_service.start_sprint(ctx)


@router.post("/projects/{key}/sprints/{sprint_id}/complete")
def complete_sprint(
    key: str, sprint_id: uuid.UUID, body: CompleteIn, ctx: Ctx = require("sprints.complete")
) -> dict[str, Any]:
    return sprint_service.complete_sprint(ctx, body.carry_to)


@router.delete("/projects/{key}/sprints/{sprint_id}", status_code=204)
def delete_sprint(key: str, sprint_id: uuid.UUID, ctx: Ctx = require("sprints.delete")) -> Response:
    sprint_service.delete_sprint(ctx)
    return Response(status_code=204)


@router.get("/projects/{key}/stats")
def project_stats(key: str, ctx: Ctx = require("stats.read")) -> dict[str, Any]:
    assert ctx.project is not None
    return reports.project_stats(ctx.db, ctx.project)


def _csv(request: Request, ctx: Ctx, project_id: uuid.UUID | None, name: str) -> StreamingResponse:
    audit(
        ctx.db,
        ctx.actor.user_id,
        "export.csv",
        target_type="project" if project_id else None,
        target_id=project_id,
        ip=ctx.ip,
    )
    ctx.db.commit()
    filename = f"planwise-{name}-{utcnow():%Y%m%d}.csv"
    return StreamingResponse(
        reports.export_rows(request.app.state.db, project_id),
        media_type="text/csv; charset=utf-8",
        headers={"Content-Disposition": f'attachment; filename="{filename}"'},
    )


@router.get("/projects/{key}/export.csv")
def export_project(
    key: str, request: Request, ctx: Ctx = require("project.export")
) -> StreamingResponse:
    assert ctx.project is not None
    return _csv(request, ctx, ctx.project.id, ctx.project.key.lower())


@router.get("/admin/export.csv")
def export_all(request: Request, ctx: Ctx = require("admin.export")) -> StreamingResponse:
    return _csv(request, ctx, None, "all")


@router.get("/admin/adoption")
def adoption(ctx: Ctx = require("admin.adoption")) -> dict[str, Any]:
    return reports.adoption(ctx.db)
