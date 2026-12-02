"""Attachments (architecture.md 4.4). Saving an issue or comment claims every staged
upload of the same person that its text references as `attachment:<uuid>`."""

from __future__ import annotations

import uuid

from sqlalchemy import update

from app.authz import Ctx
from app.core.markdown import attachment_ids
from app.models import Attachment, Issue


def claim_for_text(ctx: Ctx, issue: Issue, comment_id: uuid.UUID | None, text: str) -> int:
    ids = attachment_ids(text)
    if not ids:
        return 0
    result = ctx.db.execute(
        update(Attachment)
        .where(
            Attachment.id.in_(ids),
            Attachment.project_id == issue.project_id,
            Attachment.state == "staged",
            Attachment.uploaded_by == ctx.actor.user_id,
        )
        .values(state="attached", issue_id=issue.id, comment_id=comment_id)
    )
    return result.rowcount or 0
