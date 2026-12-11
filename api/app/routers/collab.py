"""/api/v1: the board, card moves, comments, uploads and attachments."""

from __future__ import annotations

import uuid
from typing import Any

import anyio
from fastapi import APIRouter, Query, Request, Response
from fastapi.encoders import jsonable_encoder
from fastapi.responses import FileResponse, JSONResponse
from pydantic import BaseModel, Field

from app.authz import Ctx, require
from app.core.errors import AppError
from app.services import attachments as files
from app.services import board as board_service
from app.services import comments as comment_service
from app.services.issues import issue_detail, require_live

router = APIRouter(tags=["collaboration"])


class MoveIn(BaseModel):
    status_id: uuid.UUID
    after_id: uuid.UUID | None = None
    before_id: uuid.UUID | None = None


class CommentIn(BaseModel):
    body_md: str = Field(max_length=200_000)


class NewCommentIn(CommentIn):
    # An internal note: never shown to a ticket's requester (docs/ticketing.md).
    is_internal: bool = False


class AttachIn(BaseModel):
    attachment_ids: list[uuid.UUID] = Field(min_length=1, max_length=20)


@router.get("/projects/{key}/board", response_model=None)
def get_board(
    key: str,
    request: Request,
    column_limit: int = Query(default=board_service.COLUMN_LIMIT, ge=1, le=1000),
    sprint: str = "active",
    ctx: Ctx = require("board.read"),
) -> dict[str, Any] | Response:
    etag, body = board_service.board(
        ctx,
        column_limit=column_limit,
        show_all=sprint == "all",
        if_none_match=request.headers.get("if-none-match"),
    )
    if body is None:
        return Response(status_code=304, headers={"ETag": etag})
    return JSONResponse(jsonable_encoder(body), headers={"ETag": etag})


@router.post("/issues/{issue_key}/move")
def move_issue(issue_key: str, body: MoveIn, ctx: Ctx = require("issue.move")) -> dict[str, Any]:
    issue = board_service.move(ctx, body.status_id, body.after_id, body.before_id)
    return issue_detail(ctx.db, issue)


@router.get("/issues/{issue_key}/comments")
def list_comments(issue_key: str, ctx: Ctx = require("comments.list")) -> list[Any]:
    return comment_service.list_comments(ctx, ctx.resource)


@router.post("/issues/{issue_key}/comments", status_code=201)
def add_comment(
    issue_key: str, body: NewCommentIn, ctx: Ctx = require("comments.create")
) -> dict[str, Any]:
    return comment_service.add_comment(ctx, body.body_md, body.is_internal)


@router.patch("/comments/{comment_id}")
def edit_comment(
    comment_id: uuid.UUID, body: CommentIn, ctx: Ctx = require("comment.update")
) -> dict[str, Any]:
    return comment_service.edit_comment(ctx, body.body_md)


@router.delete("/comments/{comment_id}")
def delete_comment(comment_id: uuid.UUID, ctx: Ctx = require("comment.delete")) -> dict[str, Any]:
    return comment_service.delete_comment(ctx)


@router.post("/projects/{key}/uploads", status_code=201)
async def upload(
    key: str, request: Request, ctx: Ctx = require("uploads.create")
) -> dict[str, Any]:
    """Raw body (not multipart). The file name travels URL-encoded in X-Filename."""
    settings = ctx.settings
    await anyio.to_thread.run_sync(files.check_disk, settings)
    await anyio.to_thread.run_sync(files.check_daily_cap, ctx.db, settings, ctx.actor.user_id)
    # Give the database connection back while the file arrives. A slow upload would hold
    # one of the few pooled connections, and Postgres ends a transaction left idle for 60 s.
    await anyio.to_thread.run_sync(ctx.db.commit)
    temp, size, sha = await files.receive_to_temp(settings, request.stream())
    name = request.headers.get("x-filename", "file")
    return await anyio.to_thread.run_sync(files.store_upload, ctx, temp, size, sha, name)


@router.get("/issues/{issue_key}/attachments")
def list_attachments(issue_key: str, ctx: Ctx = require("issue.attachments.list")) -> list[Any]:
    return files.list_for_issue(ctx.db, ctx.resource)


@router.post("/issues/{issue_key}/attachments")
def attach(
    issue_key: str, body: AttachIn, ctx: Ctx = require("issue.attachments.add")
) -> list[Any]:
    require_live(ctx.resource)
    claimed = files.claim(ctx, ctx.resource, None, set(body.attachment_ids))
    if len(claimed) != len(set(body.attachment_ids)):
        raise AppError(
            "validation_failed",
            message="Some files couldn't be attached. Upload them again.",
            details={"fields": [{"field": "attachment_ids", "problem": "Upload the files again."}]},
        )
    return files.list_for_issue(ctx.db, ctx.resource)


@router.get("/attachments/{attachment_id}/content", response_model=None)
def attachment_content(
    attachment_id: uuid.UUID, ctx: Ctx = require("attachment.read")
) -> FileResponse:
    attachment = files.readable(ctx)
    path = files.file_path(ctx.settings, attachment)
    if not path.is_file():
        raise AppError("file_missing")
    return FileResponse(
        path,
        media_type=attachment.mime_type,
        headers=files.content_headers(attachment),
    )


@router.delete("/attachments/{attachment_id}", status_code=204)
def delete_attachment(
    attachment_id: uuid.UUID, ctx: Ctx = require("attachment.delete")
) -> Response:
    files.remove(ctx)
    return Response(status_code=204)
