"""/api/v1/admin: global-Admin screens (people, invites, status page, audit trail)."""

from __future__ import annotations

import uuid
from datetime import date
from typing import Any, Literal

from fastapi import APIRouter, BackgroundTasks, Query, Request, Response
from pydantic import BaseModel, Field
from sqlalchemy import select

from app.authz import Ctx, require
from app.core.errors import AppError
from app.core.mail import MailConnectionError, Mailer, build_message, send_one
from app.models import Client, Project, User
from app.services import activity
from app.services import admin as service
from app.services import auth as auth_service
from app.services.common import audit, field_error, utcnow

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
    ai_access: bool | None = None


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
            "the Planwise help portal, where you can raise and follow requests"
            if invite.account_type == "requester"
            else f"Planwise{where}, the team's work tracker"
        )
        background.add_task(
            send_one,
            settings,
            invite.email,
            "You're invited to Planwise",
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
    return {
        "level": worst,
        "checks": checks,
        "version": request.app.state.settings.planwise_version,
    }


@router.post("/status/test-email")
def test_email(request: Request, ctx: Ctx = require("admin.status.test_email")) -> dict[str, Any]:
    settings = request.app.state.settings
    if not settings.smtp_configured:
        raise AppError("smtp_not_configured")
    message = build_message(
        settings,
        ctx.actor.email,
        "Planwise test email",
        "This is a test email from Planwise. If you can read it, email works.",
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


# --- the activity log (F-02) ------------------------------------------------------------
def _activity_filters(
    user: uuid.UUID | None, project: str | None, start: date | None, end: date | None, ctx: Ctx
) -> activity.Filters:
    project_id = None
    if project:
        found = ctx.db.scalar(select(Project).where(Project.key == project.upper()))
        if found is None:
            raise AppError("not_found", message="There is no project with that key.")
        project_id = found.id
    if start and end and start > end:
        raise field_error("start", "The start date is after the end date.")
    return activity.Filters(user_id=user, project_id=project_id, start=start, end=end)


@router.get("/activity")
def activity_log(
    user: uuid.UUID | None = None,
    project: str | None = Query(default=None, max_length=10),
    start: date | None = None,
    end: date | None = None,
    ctx: Ctx = require("admin.audit"),
) -> dict[str, Any]:
    filters = _activity_filters(user, project, start, end, ctx)
    return activity.activity(ctx.db, filters, ctx.settings.tz)


@router.get("/activity.{fmt}")
def activity_export(
    fmt: Literal["csv", "xlsx"],
    user: uuid.UUID | None = None,
    project: str | None = Query(default=None, max_length=10),
    start: date | None = None,
    end: date | None = None,
    ctx: Ctx = require("admin.audit"),
) -> Response:
    filters = _activity_filters(user, project, start, end, ctx)
    log = activity.activity(ctx.db, filters, ctx.settings.tz, limit=activity.EXPORT_LIMIT)
    audit(
        ctx.db,
        ctx.actor.user_id,
        f"activity.{fmt}",
        target_type="project" if filters.project_id else None,
        target_id=filters.project_id,
        ip=ctx.ip,
        details={
            "user": str(user) if user else None,
            "start": str(start) if start else None,
            "end": str(end) if end else None,
            "rows": len(log["entries"]),
        },
    )
    ctx.db.commit()
    name = f"planwise-activity-{utcnow():%Y%m%d}.{fmt}"
    headers = {"Content-Disposition": f'attachment; filename="{name}"'}
    if fmt == "csv":
        body = activity.to_csv(log, ctx.settings.tz).encode("utf-8")
        return Response(body, media_type="text/csv; charset=utf-8", headers=headers)
    return Response(
        activity.to_xlsx(log, ctx.settings.tz),
        media_type="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        headers=headers,
    )
