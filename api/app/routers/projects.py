"""/api/v1/projects (and members), /api/v1/users, /api/v1/me/preferences."""

from __future__ import annotations

import uuid
from datetime import date
from typing import Any, Literal

from fastapi import APIRouter, Query, Response
from pydantic import BaseModel, Field
from sqlalchemy import select

from app.authz import Ctx, require
from app.models import NotificationPref
from app.project_templates import TEMPLATES, build_project, gallery
from app.services import projects as service
from app.services.common import MAX_OFFSET, field_error, utcnow

router = APIRouter(tags=["projects"])

Role = Literal["viewer", "member", "admin"]


class ProjectIn(BaseModel):
    key: str = Field(max_length=10)
    name: str = Field(max_length=80)
    description: str = Field(default="", max_length=2000)
    owner_id: uuid.UUID | None = None
    group_id: uuid.UUID | None = None
    start_date: date | None = None
    end_date: date | None = None
    is_strict: bool = False
    template_key: str | None = Field(default=None, max_length=40)


class GroupIn(BaseModel):
    name: str = Field(max_length=80)


class ProjectPatch(BaseModel):
    name: str | None = Field(default=None, max_length=80)
    description: str | None = Field(default=None, max_length=2000)
    sprints_enabled: bool | None = None
    story_points_enabled: bool | None = None
    done_window_days: int | None = Field(default=None, ge=1, le=365)
    owner_id: uuid.UUID | None = None
    group_id: uuid.UUID | None = None
    start_date: date | None = None
    end_date: date | None = None
    is_strict: bool | None = None
    modules: dict[str, bool] | None = Field(default=None, max_length=20)
    client_id: uuid.UUID | None = None


class MemberIn(BaseModel):
    role: Role


class PrefsIn(BaseModel):
    email_mode: Literal["off", "immediate", "daily"]
    mentions_immediately: bool = True


@router.get("/projects")
def list_projects(include_archived: bool = False, ctx: Ctx = require("projects.list")) -> list[Any]:
    return service.list_projects(ctx.db, ctx.actor, include_archived)


@router.post("/projects", status_code=201)
def create_project(body: ProjectIn, ctx: Ctx = require("projects.create")) -> dict[str, Any]:
    if body.template_key and body.template_key not in TEMPLATES:
        raise field_error("template_key", "Choose one of the templates.")
    project = service.create_project(
        ctx.db,
        ctx.actor.user_id,
        body.key,
        body.name,
        body.description,
        ip=ctx.ip,
        owner_id=body.owner_id,
        group_id=body.group_id,
        start_date=body.start_date,
        end_date=body.end_date,
        is_strict=body.is_strict,
        template_key=body.template_key,
    )
    if body.template_key:
        start = body.start_date or utcnow().astimezone(ctx.settings.tz).date()
        build_project(ctx.db, project, ctx.actor.user_id, TEMPLATES[body.template_key], start)
    return service.project_detail(ctx.db, project, "admin")


@router.get("/project-templates")
def project_templates(ctx: Ctx = require("project_templates.list")) -> list[Any]:
    return gallery()


@router.get("/project-groups")
def list_groups(ctx: Ctx = require("project_groups.list")) -> list[Any]:
    return service.list_groups(ctx.db, ctx.actor)


@router.post("/project-groups", status_code=201)
def create_group(body: GroupIn, ctx: Ctx = require("project_groups.create")) -> dict[str, Any]:
    return service.create_group(ctx.db, body.name)


@router.get("/projects/{key}")
def get_project(key: str, ctx: Ctx = require("project.read")) -> dict[str, Any]:
    assert ctx.project is not None
    return service.project_detail(ctx.db, ctx.project, ctx.role)


@router.patch("/projects/{key}")
def update_project(
    key: str, body: ProjectPatch, ctx: Ctx = require("project.update")
) -> dict[str, Any]:
    return service.update_project(ctx, body.model_dump(exclude_unset=True))


@router.post("/projects/{key}/archive")
def archive_project(key: str, ctx: Ctx = require("project.archive")) -> dict[str, Any]:
    return service.set_archived(ctx, True)


@router.post("/projects/{key}/unarchive")
def unarchive_project(key: str, ctx: Ctx = require("project.unarchive")) -> dict[str, Any]:
    return service.set_archived(ctx, False)


@router.get("/projects/{key}/members")
def list_members(key: str, ctx: Ctx = require("members.list")) -> list[Any]:
    assert ctx.project is not None
    return service.list_members(ctx.db, ctx.project.id)


@router.put("/projects/{key}/members/{user_id}")
def set_member(
    key: str, user_id: uuid.UUID, body: MemberIn, ctx: Ctx = require("members.update")
) -> dict[str, Any]:
    return service.set_member(ctx, user_id, body.role)


@router.delete("/projects/{key}/members/{user_id}", status_code=204)
def remove_member(key: str, user_id: uuid.UUID, ctx: Ctx = require("members.remove")) -> Response:
    service.remove_member(ctx, user_id)
    return Response(status_code=204)


@router.get("/users")
def user_directory(
    response: Response,
    q: str | None = None,
    limit: int = Query(default=50, ge=1, le=200),
    offset: int = Query(default=0, ge=0, le=MAX_OFFSET),
    ctx: Ctx = require("users.list"),
) -> list[Any]:
    """Active people by name. X-Total-Count says how many match, whatever the page."""
    people, total = service.directory(ctx.db, q, limit, offset)
    response.headers["X-Total-Count"] = str(total)
    return people


def _prefs_out(pref: NotificationPref | None) -> dict[str, Any]:
    if pref is None:
        return {"email_mode": "immediate", "mentions_immediately": True}
    return {"email_mode": pref.email_mode, "mentions_immediately": pref.mentions_immediately}


@router.get("/me/preferences")
def get_prefs(ctx: Ctx = require("prefs.read")) -> dict[str, Any]:
    return _prefs_out(ctx.db.get(NotificationPref, ctx.actor.user_id))


@router.put("/me/preferences")
def set_prefs(body: PrefsIn, ctx: Ctx = require("prefs.update")) -> dict[str, Any]:
    pref = ctx.db.scalar(
        select(NotificationPref).where(NotificationPref.user_id == ctx.actor.user_id)
    )
    if pref is None:
        pref = NotificationPref(user_id=ctx.actor.user_id)
        ctx.db.add(pref)
    pref.email_mode = body.email_mode
    pref.mentions_immediately = body.mentions_immediately
    ctx.db.flush()
    return _prefs_out(pref)
