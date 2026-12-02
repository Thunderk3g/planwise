"""/api/v1/notifications: the bell."""

from __future__ import annotations

import uuid
from typing import Any

from fastapi import APIRouter, Query

from app.authz import Ctx, require
from app.services import notifications as service

router = APIRouter(prefix="/notifications", tags=["notifications"])


@router.get("")
def list_notifications(
    unread_only: bool = False,
    before: str | None = Query(default=None, max_length=100),
    limit: int = Query(default=service.PAGE, ge=1, le=100),
    ctx: Ctx = require("notifications.list"),
) -> dict[str, Any]:
    return service.list_notifications(
        ctx.db, ctx.actor, unread_only=unread_only, before=before, limit=limit
    )


@router.get("/unread-count")
def unread_count(ctx: Ctx = require("notifications.list")) -> dict[str, int]:
    return {"unread": service.unread_count(ctx.db, ctx.actor)}


@router.post("/read-all")
def read_all(ctx: Ctx = require("notifications.mark_read")) -> dict[str, int]:
    return {"marked": service.mark_all_read(ctx.db, ctx.actor)}


@router.post("/{notification_id}/read")
def read_one(
    notification_id: uuid.UUID, ctx: Ctx = require("notifications.mark_read")
) -> dict[str, Any]:
    return service.mark_read(ctx.db, ctx.actor, notification_id)
