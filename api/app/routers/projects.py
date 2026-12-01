"""/api/v1/projects (and members), /api/v1/users, /api/v1/me/preferences."""

from __future__ import annotations

import uuid
from typing import Any, Literal

from fastapi import APIRouter, Response
from pydantic import BaseModel, Field
from sqlalchemy import select

from app.authz import Ctx, require
from app.models import NotificationPref
from app.services import projects as service

router = APIRouter(tags=["projects"])

Role = Literal["viewer", "member", "admin"]


class ProjectIn(BaseModel):
    key: str = Field(max_length=10)
    name: str = Field(max_length=80)
    description: str = Field(default="", max_length=2000)


class ProjectPatch(BaseModel):
    name: str | None = Field(default=None, max_length=80)
    description: str | None = Field(default=None, max_length=2000)
    sprints_enabled: bool | None = None
    story_points_enabled: bool | None = None
    done_window_days: int | None = Field(default=None, ge=1, le=365)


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
    project = service.create_project(
        ctx.db, ctx.actor.user_id, body.key, body.name, body.description, ip=ctx.ip
    )
    return service.project_out(project, "admin")


@router.get("/projects/{key}")
def get_project(key: str, ctx: Ctx = require("project.read")) -> dict[str, Any]:
    assert ctx.project is not None
    return service.project_out(ctx.project, ctx.role)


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
def user_directory(q: str | None = None, ctx: Ctx = require("users.list")) -> list[Any]:
    return service.directory(ctx.db, q)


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
