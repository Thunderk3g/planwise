"""/api/v1/portal: the help portal, requester side (docs/ticketing.md).

Open to every signed-in person, staff and requester accounts alike. Desk routes need an
enabled service desk; ticket routes answer only to the person who raised the ticket.
"""

from __future__ import annotations

import uuid
from typing import Any, Literal

import anyio
from fastapi import APIRouter, Query, Request, Response
from fastapi.responses import FileResponse
from pydantic import BaseModel, Field

from app.authz import Ctx, require
from app.core.errors import AppError
from app.services import attachments as files
from app.services import tickets as service

router = APIRouter(prefix="/portal", tags=["portal"])


class TicketIn(BaseModel):
    request_type_id: uuid.UUID
    title: str = Field(max_length=1000)
    description: str | None = Field(default=None, max_length=200_000)


class PortalCommentIn(BaseModel):
    body: str = Field(max_length=200_000)


class RatingIn(BaseModel):
    satisfaction: int = Field(ge=1, le=5)
    comment: str | None = Field(default=None, max_length=5000)


@router.get("/desks")
def list_desks(ctx: Ctx = require("portal.desks.list")) -> list[Any]:
    return service.desks(ctx.db)


@router.post("/desks/{key}/uploads", status_code=201)
async def upload(
    key: str, request: Request, ctx: Ctx = require("portal.uploads.create")
) -> dict[str, Any]:
    """Like POST /projects/{key}/uploads: the raw body, the name URL-encoded in X-Filename."""
    settings = ctx.settings
    await anyio.to_thread.run_sync(files.check_disk, settings)
    await anyio.to_thread.run_sync(files.check_daily_cap, ctx.db, settings, ctx.actor.user_id)
    temp, size, sha = await files.receive_to_temp(settings, request.stream())
    name = request.headers.get("x-filename", "file")

    def store() -> dict[str, Any]:
        return files.store_upload(ctx, temp, size, sha, name, portal=True)

    return await anyio.to_thread.run_sync(store)


@router.post("/desks/{key}/tickets", status_code=201)
def create_ticket(
    key: str, body: TicketIn, ctx: Ctx = require("portal.tickets.create")
) -> dict[str, Any]:
    assert ctx.project is not None
    ticket, issue = service.create_ticket(ctx, body.model_dump())
    return service.portal_ticket_out(ctx.db, ctx.project, ticket, issue)


@router.get("/tickets")
def list_tickets(
    response: Response,
    state: Literal["open", "closed", "all"] = "open",
    limit: int = Query(default=service.MY_TICKETS_MAX, ge=1, le=service.MY_TICKETS_MAX),
    offset: int = Query(default=0, ge=0),
    ctx: Ctx = require("portal.tickets.list"),
) -> list[Any]:
    """The person's tickets. X-Total-Count says how many there are, whatever the page."""
    tickets, total = service.my_tickets(ctx.db, ctx.actor.user_id, state, limit, offset)
    response.headers["X-Total-Count"] = str(total)
    return tickets


@router.get("/tickets/{issue_key}")
def get_ticket(issue_key: str, ctx: Ctx = require("portal.ticket.read")) -> dict[str, Any]:
    assert ctx.project is not None
    ticket, issue = ctx.resource
    return service.portal_ticket_out(ctx.db, ctx.project, ticket, issue)


@router.post("/tickets/{issue_key}/comments", status_code=201)
def add_comment(
    issue_key: str, body: PortalCommentIn, ctx: Ctx = require("portal.ticket.comment")
) -> dict[str, Any]:
    return service.add_portal_comment(ctx, body.body)


@router.post("/tickets/{issue_key}/resolve")
def resolve(issue_key: str, ctx: Ctx = require("portal.ticket.resolve")) -> dict[str, Any]:
    return service.resolve(ctx)


@router.put("/tickets/{issue_key}/rating")
def rate(
    issue_key: str, body: RatingIn, ctx: Ctx = require("portal.ticket.rate")
) -> dict[str, Any]:
    return service.rate(ctx, body.satisfaction, body.comment)


@router.get("/attachments/{attachment_id}/content", response_model=None)
def attachment_content(
    attachment_id: uuid.UUID, ctx: Ctx = require("portal.attachment.read")
) -> FileResponse:
    """A file the person uploaded, or one on their own ticket that is not on an internal note."""
    attachment = ctx.resource
    path = files.file_path(ctx.settings, attachment)
    if not path.is_file():
        raise AppError("file_missing")
    return FileResponse(
        path, media_type=attachment.mime_type, headers=files.content_headers(attachment)
    )
