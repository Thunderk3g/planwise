"""/api/v1: the optional Meetings and AI feature (docs/meetings.md).

Every route here needs the "ai" capability: a global admin, or a person an admin has
named on the People screen.
"""

from __future__ import annotations

import uuid
from datetime import date
from typing import Any, Literal

import anyio
from fastapi import APIRouter, Query, Request, Response
from fastapi.responses import FileResponse
from pydantic import BaseModel, Field

from app.authz import Ctx, require
from app.services import assist
from app.services import integrations as settings_service
from app.services import meetings as service
from app.services.issues import require_live

router = APIRouter(tags=["meetings"])


class MeetingIn(BaseModel):
    title: str = Field(default="", max_length=200)
    held_on: date | None = None
    language: str = Field(default="unknown", max_length=10)
    minutes_language: str = Field(default="en", max_length=5)
    source: Literal["recording", "upload"] = "recording"
    filename: str = Field(default="", max_length=200)
    consent: bool = False


class ProposalPatch(BaseModel):
    title: str | None = Field(default=None, max_length=1000)
    description: str | None = Field(default=None, max_length=20_000)
    assignee_id: uuid.UUID | None = None
    due_date: date | None = None
    task_list_id: uuid.UUID | None = None
    priority: int | None = Field(default=None, ge=1, le=5)


class ServiceIn(BaseModel):
    provider: str = Field(default="", max_length=40)
    model: str = Field(default="", max_length=120)
    api_key: str = Field(default="", max_length=400)
    mode: str = Field(default="transcribe", max_length=20)


class LimitsIn(BaseModel):
    audio_retention_days: int | None = None
    monthly_audio_hours: int | None = None
    daily_drafts: int | None = None


ServiceKind = Literal["speech", "ai"]


@router.get("/projects/{key}/meetings")
def list_meetings(key: str, ctx: Ctx = require("meetings.list")) -> dict[str, Any]:
    return service.list_meetings(ctx)


@router.post("/projects/{key}/meetings", status_code=201)
def create_meeting(
    key: str, body: MeetingIn, ctx: Ctx = require("meetings.create")
) -> dict[str, Any]:
    return service.create(ctx, body.model_dump())


@router.get("/projects/{key}/meetings/{meeting_id}")
def get_meeting(
    key: str,
    meeting_id: uuid.UUID,
    view: Literal["full", "status"] = Query(default="full"),
    ctx: Ctx = require("meeting.read"),
) -> dict[str, Any]:
    """`view=status` is for polling while a meeting is worked on: the list's fields only."""
    return service.status(ctx) if view == "status" else service.detail(ctx)


@router.post("/projects/{key}/meetings/{meeting_id}/parts/{seq}")
async def add_part(
    key: str,
    meeting_id: uuid.UUID,
    seq: int,
    request: Request,
    ctx: Ctx = require("meeting.upload"),
) -> dict[str, Any]:
    """Raw body: one numbered part of the recording, under 1 MB."""
    # No database connection is held while the part arrives over a slow connection.
    await anyio.to_thread.run_sync(ctx.db.commit)
    data = await request.body()
    return await anyio.to_thread.run_sync(service.add_part, ctx, seq, data)


@router.post("/projects/{key}/meetings/{meeting_id}/finish")
def finish_meeting(
    key: str, meeting_id: uuid.UUID, ctx: Ctx = require("meeting.finish")
) -> dict[str, Any]:
    return service.finish(ctx)


@router.post("/projects/{key}/meetings/{meeting_id}/retry")
def retry_meeting(
    key: str, meeting_id: uuid.UUID, ctx: Ctx = require("meeting.retry")
) -> dict[str, Any]:
    return service.retry(ctx)


@router.delete("/projects/{key}/meetings/{meeting_id}", status_code=204)
def delete_meeting(
    key: str, meeting_id: uuid.UUID, ctx: Ctx = require("meeting.delete")
) -> Response:
    service.remove(ctx)
    return Response(status_code=204)


@router.get("/projects/{key}/meetings/{meeting_id}/audio", response_model=None)
def meeting_audio(
    key: str, meeting_id: uuid.UUID, ctx: Ctx = require("meeting.audio")
) -> FileResponse:
    return FileResponse(
        service.audio_file(ctx),
        media_type="audio/webm",
        headers={"Cache-Control": "private, no-store", "X-Content-Type-Options": "nosniff"},
    )


@router.patch("/projects/{key}/meetings/{meeting_id}/proposals/{proposal_id}")
def update_proposal(
    key: str,
    meeting_id: uuid.UUID,
    proposal_id: uuid.UUID,
    body: ProposalPatch,
    ctx: Ctx = require("meeting.proposal_update"),
) -> dict[str, Any]:
    return service.update_proposal(ctx, proposal_id, body.model_dump(exclude_unset=True))


@router.post("/projects/{key}/meetings/{meeting_id}/proposals/{proposal_id}/accept")
def accept_proposal(
    key: str,
    meeting_id: uuid.UUID,
    proposal_id: uuid.UUID,
    ctx: Ctx = require("meeting.proposal_accept"),
) -> dict[str, Any]:
    return service.accept_proposal(ctx, proposal_id)


@router.post("/projects/{key}/meetings/{meeting_id}/proposals/{proposal_id}/drop")
def drop_proposal(
    key: str,
    meeting_id: uuid.UUID,
    proposal_id: uuid.UUID,
    ctx: Ctx = require("meeting.proposal_drop"),
) -> dict[str, Any]:
    return service.drop_proposal(ctx, proposal_id)


@router.post("/projects/{key}/meetings/{meeting_id}/proposals/{proposal_id}/restore")
def restore_proposal(
    key: str,
    meeting_id: uuid.UUID,
    proposal_id: uuid.UUID,
    ctx: Ctx = require("meeting.proposal_restore"),
) -> dict[str, Any]:
    return service.drop_proposal(ctx, proposal_id, dropped=False)


@router.post("/issues/{issue_key}/ai/description")
def draft_description(issue_key: str, ctx: Ctx = require("issue.ai_description")) -> dict[str, Any]:
    require_live(ctx.resource)
    return assist.draft_description(ctx)


@router.post("/issues/{issue_key}/ai/subtasks")
def suggest_subtasks(issue_key: str, ctx: Ctx = require("issue.ai_subtasks")) -> dict[str, Any]:
    require_live(ctx.resource)
    return assist.suggest_subtasks(ctx)


@router.get("/admin/integrations")
def integrations_overview(ctx: Ctx = require("admin.integrations.read")) -> dict[str, Any]:
    return settings_service.overview(ctx.db, ctx.settings)


@router.put("/admin/integrations/limits")
def save_limits(body: LimitsIn, ctx: Ctx = require("admin.integrations.limits")) -> dict[str, Any]:
    settings_service.save_limits(ctx.db, ctx.actor, body.model_dump(), ctx.ip)
    return settings_service.overview(ctx.db, ctx.settings)


@router.put("/admin/integrations/{kind}")
def save_integration(
    kind: ServiceKind, body: ServiceIn, ctx: Ctx = require("admin.integrations.update")
) -> dict[str, Any]:
    settings_service.save_service(ctx.db, ctx.settings, ctx.actor, kind, body.model_dump(), ctx.ip)
    return settings_service.overview(ctx.db, ctx.settings)


@router.delete("/admin/integrations/{kind}")
def remove_integration(
    kind: ServiceKind, ctx: Ctx = require("admin.integrations.remove")
) -> dict[str, Any]:
    settings_service.remove_service(ctx.db, ctx.actor, kind, ctx.ip)
    return settings_service.overview(ctx.db, ctx.settings)


@router.post("/admin/integrations/{kind}/test")
def test_integration(
    kind: ServiceKind, ctx: Ctx = require("admin.integrations.test")
) -> dict[str, Any]:
    return settings_service.check_service(ctx.db, ctx.settings, ctx.actor, kind)
