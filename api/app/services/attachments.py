"""Attachments (architecture.md 4.4, D5, M15).

Upload: the raw body is streamed to a temporary file on the attachments volume and stops at
25 MB; the type is detected from the bytes; a `staged` row is inserted, and only then is the
file moved into place. A staged file is visible only to its uploader. Saving an issue or
comment claims every `attachment:<uuid>` it references; the "Attach" button claims directly.
A daily sweep deletes files that were never claimed.
"""

from __future__ import annotations

import contextlib
import hashlib
import logging
import os
import shutil
import uuid
from collections.abc import AsyncIterator
from datetime import datetime, timedelta
from pathlib import Path
from typing import Any
from urllib.parse import quote, unquote

from sqlalchemy import delete, func, select, update
from sqlalchemy.orm import Session

from app.authz import Ctx
from app.config import Settings
from app.core.errors import AppError
from app.core.filetypes import UnsupportedFileError, detect, safe_filename
from app.core.markdown import ATTACHMENT_PATH, PORTAL_ATTACHMENT_PATH, attachment_ids
from app.models import Attachment, Comment, Issue
from app.services.common import user_brief, users_by_id, utcnow

logger = logging.getLogger("planwise.attachments")

MAX_FILE_BYTES = 25 * 1024 * 1024
STAGED_TTL = timedelta(hours=24)
CHUNK = 64 * 1024


def storage_root(settings: Settings) -> Path:
    return Path(settings.attachments_dir)


def check_disk(settings: Settings) -> None:
    root = storage_root(settings)
    root.mkdir(parents=True, exist_ok=True)
    usage = shutil.disk_usage(root)
    needed = max(settings.disk_min_free_bytes, int(usage.total * settings.disk_min_free_ratio))
    if usage.free < needed:
        logger.warning("upload refused: low disk", extra={"free": usage.free, "needed": needed})
        raise AppError("disk_full")


def check_daily_cap(db: Session, settings: Settings, user_id: uuid.UUID) -> None:
    local_midnight = (
        utcnow().astimezone(settings.tz).replace(hour=0, minute=0, second=0, microsecond=0)
    )
    used = db.scalar(
        select(func.coalesce(func.sum(Attachment.size_bytes), 0)).where(
            Attachment.uploaded_by == user_id, Attachment.created_at >= local_midnight
        )
    )
    if int(used or 0) >= settings.upload_daily_cap_bytes:
        raise AppError("upload_cap")


async def receive_to_temp(
    settings: Settings, chunks: AsyncIterator[bytes]
) -> tuple[Path, int, str]:
    """Stream the request body to a temporary file; stop at 25 MB."""
    tmp_dir = storage_root(settings) / "tmp"
    tmp_dir.mkdir(parents=True, exist_ok=True)
    path = tmp_dir / f"{uuid.uuid4().hex}.part"
    digest = hashlib.sha256()
    size = 0
    try:
        with path.open("wb") as handle:
            async for chunk in chunks:
                size += len(chunk)
                if size > MAX_FILE_BYTES:
                    raise AppError("payload_too_large", message="Files can be up to 25 MB.")
                digest.update(chunk)
                handle.write(chunk)
    except BaseException:
        path.unlink(missing_ok=True)
        raise
    if size == 0:
        path.unlink(missing_ok=True)
        raise AppError("unsupported_file_type", message="That file is empty.")
    return path, size, digest.hexdigest()


def attachment_out(
    attachment: Attachment, uploader: Any = None, *, portal: bool = False
) -> dict[str, Any]:
    is_image = attachment.mime_type.startswith("image/")
    token = f"attachment:{attachment.id}"
    return {
        "id": attachment.id,
        "filename": attachment.filename,
        "mime_type": attachment.mime_type.split(";")[0],
        "size_bytes": attachment.size_bytes,
        "is_image": is_image,
        "state": attachment.state,
        "issue_id": attachment.issue_id,
        "comment_id": attachment.comment_id,
        "url": f"{PORTAL_ATTACHMENT_PATH if portal else ATTACHMENT_PATH}{attachment.id}/content",
        "markdown": f"![{attachment.filename}]({token})"
        if is_image
        else f"[{attachment.filename}]({token})",
        "uploaded_by": user_brief(uploader) if uploader is not None else None,
        "created_at": attachment.created_at,
        "deleted_at": attachment.deleted_at,
    }


def store_upload(
    ctx: Ctx, temp: Path, size: int, sha256: str, raw_name: str, *, portal: bool = False
) -> dict[str, Any]:
    """Detect the type, insert the staged row, then move the file into place.

    The file belongs to `ctx.project` (for the portal, the service desk); `portal` makes its
    `url` point at the portal download route.
    """
    assert ctx.project is not None
    settings: Settings = ctx.settings
    filename = unquote(raw_name or "file")[:255]
    try:
        kind = detect(temp, filename)
    except UnsupportedFileError as exc:
        temp.unlink(missing_ok=True)
        logger.info(
            "upload refused", extra={"detected": exc.detected, "user_id": str(ctx.actor.user_id)}
        )
        raise AppError("unsupported_file_type") from exc
    attachment_id = uuid.uuid4()
    now = utcnow()
    storage_key = f"{now:%Y/%m}/{attachment_id}"
    attachment = Attachment(
        id=attachment_id,
        project_id=ctx.project.id,
        state="staged",
        uploaded_by=ctx.actor.user_id,
        filename=safe_filename(filename, kind),
        storage_key=storage_key,
        mime_type=kind.mime,
        size_bytes=size,
        sha256=sha256,
    )
    ctx.db.add(attachment)
    ctx.db.flush()
    final = storage_root(settings) / storage_key
    final.parent.mkdir(parents=True, exist_ok=True)
    os.replace(temp, final)
    logger.info(
        "file uploaded",
        extra={"attachment_id": str(attachment_id), "type": kind.mime, "size": size},
    )
    return attachment_out(attachment, portal=portal)


def file_path(settings: Settings, attachment: Attachment) -> Path:
    root = storage_root(settings).resolve()
    path = (root / attachment.storage_key).resolve()
    if root not in path.parents:
        raise AppError("not_found")
    return path


def readable(ctx: Ctx) -> Attachment:
    """The attachment from the policy lookup, if this person may see it."""
    attachment: Attachment = ctx.resource
    if attachment.state == "staged" and attachment.uploaded_by != ctx.actor.user_id:
        raise ctx.deny(404, "staged_not_owner")
    if attachment.state == "deleted":
        raise AppError("file_missing", message="This file was deleted.")
    return attachment


def content_headers(attachment: Attachment) -> dict[str, str]:
    """Always a download; never rendered by the browser (architecture.md 4.4)."""
    return {
        "Content-Disposition": f"attachment; filename*=UTF-8''{quote(attachment.filename)}",
        "Content-Security-Policy": "sandbox",
        "X-Content-Type-Options": "nosniff",
        "Cache-Control": "private, max-age=86400",
    }


def _record(ctx: Ctx, issue: Issue, attachments: list[Attachment], kind: str) -> None:
    from app.services.issues import event

    for attachment in attachments:
        value = {"id": str(attachment.id), "filename": attachment.filename}
        if kind == "attachment_added":
            event(ctx.db, issue, ctx.actor.user_id, kind, new=value)
        else:
            event(ctx.db, issue, ctx.actor.user_id, kind, old=value)


def claim(
    ctx: Ctx, issue: Issue, comment_id: uuid.UUID | None, ids: set[uuid.UUID]
) -> list[Attachment]:
    if not ids:
        return []
    rows = ctx.db.scalars(
        select(Attachment)
        .where(
            Attachment.id.in_(ids),
            Attachment.project_id == issue.project_id,
            Attachment.state == "staged",
            Attachment.uploaded_by == ctx.actor.user_id,
        )
        .with_for_update()
    ).all()
    for attachment in rows:
        attachment.state = "attached"
        attachment.issue_id = issue.id
        attachment.comment_id = comment_id
    ctx.db.flush()
    _record(ctx, issue, list(rows), "attachment_added")
    return list(rows)


def claim_for_text(ctx: Ctx, issue: Issue, comment_id: uuid.UUID | None, text: str) -> int:
    return len(claim(ctx, issue, comment_id, attachment_ids(text)))


def list_for_issue(
    db: Session, issue: Issue, *, portal: bool = False, exclude_internal: bool = False
) -> list[dict[str, Any]]:
    """The issue's files. For the portal: download links through the portal route, and
    nothing from internal notes (`exclude_internal`)."""
    query = select(Attachment).where(
        Attachment.issue_id == issue.id, Attachment.state == "attached"
    )
    if exclude_internal:
        public = select(Comment.id).where(
            Comment.id == Attachment.comment_id,
            Comment.is_internal.is_(False),
            Comment.deleted_at.is_(None),
        )
        query = query.where(Attachment.comment_id.is_(None) | public.exists())
    rows = db.scalars(query.order_by(Attachment.created_at)).all()
    users = users_by_id(db, {a.uploaded_by for a in rows})
    return [attachment_out(a, users.get(a.uploaded_by), portal=portal) for a in rows]


def remove(ctx: Ctx) -> None:
    attachment: Attachment = ctx.resource
    if attachment.state == "deleted":
        return
    if attachment.uploaded_by != ctx.actor.user_id and not ctx.is_project_admin:
        raise ctx.deny(403, "not_uploader")
    path = file_path(ctx.settings, attachment)
    previous = attachment.state
    attachment.state = "deleted"
    attachment.deleted_at = utcnow()
    attachment.deleted_by = ctx.actor.user_id
    if previous == "attached" and attachment.issue_id:
        issue = ctx.db.get(Issue, attachment.issue_id)
        if issue is not None:
            _record(ctx, issue, [attachment], "attachment_removed")
    ctx.db.flush()
    path.unlink(missing_ok=True)


def sweep_staged(db: Session, settings: Settings, now: datetime | None = None) -> int:
    """Delete uploads never attached to anything within 24 hours (daily task)."""
    cutoff = (now or utcnow()) - STAGED_TTL
    stale = db.scalars(
        select(Attachment).where(Attachment.state == "staged", Attachment.created_at < cutoff)
    ).all()
    for attachment in stale:
        with contextlib.suppress(AppError):
            file_path(settings, attachment).unlink(missing_ok=True)
    if stale:
        db.execute(delete(Attachment).where(Attachment.id.in_([a.id for a in stale])))
    tmp = storage_root(settings) / "tmp"
    if tmp.is_dir():
        for leftover in tmp.glob("*.part"):
            if datetime.fromtimestamp(leftover.stat().st_mtime, tz=cutoff.tzinfo) < cutoff:
                leftover.unlink(missing_ok=True)
    return len(stale)


def detach_comment(
    db: Session, comment_id: uuid.UUID, settings: Settings, actor_id: uuid.UUID
) -> None:
    """A deleted comment loses its files too (architecture.md A6)."""
    rows = db.scalars(
        select(Attachment).where(
            Attachment.comment_id == comment_id, Attachment.state == "attached"
        )
    ).all()
    now = utcnow()
    for attachment in rows:
        with contextlib.suppress(AppError):
            file_path(settings, attachment).unlink(missing_ok=True)
    db.execute(
        update(Attachment)
        .where(Attachment.comment_id == comment_id, Attachment.state == "attached")
        .values(state="deleted", deleted_at=now, deleted_by=actor_id)
    )
