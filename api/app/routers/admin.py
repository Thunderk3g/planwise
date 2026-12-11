"""/api/v1/admin: global-Admin screens (people, invites, status page, audit trail)."""

from __future__ import annotations

import uuid
from typing import Any, Literal

from fastapi import APIRouter, BackgroundTasks, Request, Response
from pydantic import BaseModel, Field

from app.authz import Ctx, require
from app.core.errors import AppError
from app.core.mail import MailConnectionError, Mailer, build_message, send_one
from app.models import Client, User
from app.services import admin as service
from app.services import auth as auth_service
from app.services.common import audit

router = APIRouter(prefix="/admin", tags=["admin"])


class InviteIn(BaseModel):
    email: str = Field(max_length=254)
    make_admin: bool = False
    project_key: str | None = Field(default=None, max_length=10)
    project_role: Literal["viewer", "member", "admin"] | None = None
    # "requester": a portal-only account (docs/ticketing.md); it can't carry a project or admin.
    account_type: Literal["staff", "requester"] = "staff"
    client_id: uuid.UUID | None = None


class UserPatch(BaseModel):
    display_name: str | None = Field(default=None, max_length=80)
    is_admin: bool | None = None
    is_active: bool | None = None
    account_type: Literal["staff", "requester"] | None = None
    client_id: uuid.UUID | None = None


@router.get("/users")
def list_users(request: Request, ctx: Ctx = require("admin.users.list")) -> dict[str, Any]:
    return service.list_users(ctx.db, request.app.state.limiter)


@router.patch("/users/{user_id}")
def update_user(
    user_id: uuid.UUID, body: UserPatch, ctx: Ctx = require("admin.users.update")
) -> dict[str, Any]:
    return service.update_user(
        ctx.db, ctx.actor, user_id, body.model_dump(exclude_unset=True), ctx.ip
    )


@router.post("/users/{user_id}/reset-link")
def reset_link(
    user_id: uuid.UUID, request: Request, ctx: Ctx = require("admin.users.reset_link")
) -> dict[str, Any]:
    user = ctx.db.get(User, user_id)
    if user is None or not user.is_active:
        raise AppError("not_found", message="We can't find an active person with that ID.")
    link = auth_service.create_reset(ctx.db, request.app.state.settings, user, ctx.actor.user_id)
    audit(
        ctx.db,
        ctx.actor.user_id,
        "password_reset.link_created",
        target_type="user",
        target_id=user.id,
        ip=ctx.ip,
    )
    return {"link": link, "expires_in_hours": 24}


@router.post("/users/{user_id}/clear-lock", status_code=204)
def clear_lock(
    user_id: uuid.UUID, request: Request, ctx: Ctx = require("admin.users.clear_lock")
) -> Response:
    user = ctx.db.get(User, user_id)
    if user is None:
        raise AppError("not_found", message="We can't find that person.")
    request.app.state.limiter.clear_lock(user.email)
    audit(
        ctx.db,
        ctx.actor.user_id,
        "user.sign_in_lock_cleared",
        target_type="user",
        target_id=user.id,
        ip=ctx.ip,
    )
    return Response(status_code=204)


@router.get("/invites")
def list_invites(request: Request, ctx: Ctx = require("admin.invites.list")) -> list[Any]:
    return service.list_users(ctx.db, request.app.state.limiter)["invites"]


@router.post("/invites", status_code=201)
def create_invite(
    body: InviteIn,
    request: Request,
    background: BackgroundTasks,
    ctx: Ctx = require("admin.invites.create"),
) -> dict[str, Any]:
    settings = request.app.state.settings
    invite, link, project = auth_service.create_invite(
        ctx.db,
        settings,
        ctx.actor.user_id,
        body.email,
        make_admin=body.make_admin,
        project_key=body.project_key,
        project_role=body.project_role,
        ip=ctx.ip,
        account_type=body.account_type,
        client_id=body.client_id,
    )
    if settings.smtp_configured:
        where = f" to the {project.name} project" if project else ""
        what = (
            "the TaskHub help portal, where you can raise and follow requests"
            if invite.account_type == "requester"
            else f"TaskHub{where}, the team's work tracker"
        )
        background.add_task(
            send_one,
            settings,
            invite.email,
            "You're invited to TaskHub",
            f"{ctx.actor.display_name} invited you to {what}.\n\n"
            f"Open this link within 72 hours to choose your password:\n\n{link}",
        )
    return {
        "invite": auth_service.invite_out(
            invite, project, ctx.db.get(Client, invite.client_id) if invite.client_id else None
        ),
        "link": link,
        "emailed": settings.smtp_configured,
    }


@router.delete("/invites/{invite_id}", status_code=204)
def revoke_invite(invite_id: uuid.UUID, ctx: Ctx = require("admin.invites.revoke")) -> Response:
    auth_service.revoke_invite(ctx.db, ctx.actor.user_id, invite_id, ctx.ip)
    return Response(status_code=204)


@router.get("/status")
def status(request: Request, ctx: Ctx = require("admin.status.read")) -> dict[str, Any]:
    checks = service.status_checks(ctx.db, request.app.state.settings)
    worst = "ok"
    for check in checks:
        if check["level"] == "critical" or (check["level"] == "warn" and worst == "ok"):
            worst = check["level"]
    return {"level": worst, "checks": checks, "version": request.app.state.settings.taskhub_version}


@router.post("/status/test-email")
def test_email(request: Request, ctx: Ctx = require("admin.status.test_email")) -> dict[str, Any]:
    settings = request.app.state.settings
    if not settings.smtp_configured:
        raise AppError("smtp_not_configured")
    message = build_message(
        settings,
        ctx.actor.email,
        "TaskHub test email",
        "This is a test email from TaskHub. If you can read it, email works.",
    )
    try:
        with Mailer(settings) as mailer:
            mailer.send(message)
    except (MailConnectionError, OSError) as exc:
        return {"sent": False, "error": str(exc)[:300]}
    return {"sent": True, "to": ctx.actor.email}


@router.get("/audit")
def audit_log(ctx: Ctx = require("admin.audit")) -> list[Any]:
    return service.audit_log(ctx.db)
