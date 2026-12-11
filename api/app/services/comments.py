"""Comments with @mentions (architecture.md 4.1, 6.2, A6).

Internal notes (`is_internal`) are comments that a ticket's requester never sees
(docs/ticketing.md). Editing a comment never changes whether it is internal.
"""

from __future__ import annotations

import uuid
from typing import Any

from sqlalchemy import select
from sqlalchemy.orm import Session

from app.authz import Ctx
from app.core.errors import AppError
from app.core.markdown import mentioned_user_ids, render
from app.core.session import Actor
from app.core.text import clean
from app.models import Attachment, Comment, Issue, Project, ProjectMember, User
from app.services.attachments import attachment_out, claim_for_text, detach_comment
from app.services.common import field_error, user_brief, users_by_id, utcnow
from app.services.issues import MAX_TEXT, event, issue_key, require_live
from app.services.notify import notify


def _body(value: str) -> str:
    text = clean(value or "").strip()
    if not text:
        raise field_error("body_md", "Write something first.")
    if len(text.encode("utf-8")) > MAX_TEXT:
        raise field_error("body_md", "The comment is too long (100 KB at most).")
    return text


def _check_mentions(db: Session, project_id: uuid.UUID, text: str) -> set[uuid.UUID]:
    """Everyone mentioned must be an active member of the project (architecture.md 4.1)."""
    mentioned = mentioned_user_ids(text)
    if not mentioned:
        return set()
    members = set(
        db.scalars(
            select(ProjectMember.user_id)
            .join(User, User.id == ProjectMember.user_id)
            .where(
                ProjectMember.project_id == project_id,
                ProjectMember.user_id.in_(mentioned),
                User.is_active.is_(True),
            )
        )
    )
    if mentioned - members:
        raise field_error("body_md", "You can only mention members of this project.")
    return mentioned


def comment_out(
    comment: Comment,
    users: dict[uuid.UUID, User],
    files: list[Attachment],
    actor: Actor,
    is_admin: bool,
) -> dict[str, Any]:
    deleted = comment.deleted_at is not None
    names = {u.id: u.display_name for u in users.values()}
    return {
        "id": comment.id,
        "author": user_brief(users.get(comment.author_id)),
        "body_md": None if deleted else comment.body_md,
        "body_html": "" if deleted else render(comment.body_md, names),
        "is_internal": comment.is_internal,
        "created_at": comment.created_at,
        "edited_at": comment.edited_at,
        "deleted_at": comment.deleted_at,
        "deleted_by": user_brief(users.get(comment.deleted_by)) if comment.deleted_by else None,
        "attachments": [attachment_out(f) for f in files] if not deleted else [],
        "can_edit": not deleted and comment.author_id == actor.user_id,
        "can_delete": not deleted and (comment.author_id == actor.user_id or is_admin),
    }


def list_comments(ctx: Ctx, issue: Issue) -> list[dict[str, Any]]:
    comments = ctx.db.scalars(
        select(Comment).where(Comment.issue_id == issue.id).order_by(Comment.created_at, Comment.id)
    ).all()
    ids: set[uuid.UUID | None] = set()
    for c in comments:
        ids |= {c.author_id, c.deleted_by} | set(mentioned_user_ids(c.body_md or ""))
    users = users_by_id(ctx.db, ids)
    files: dict[uuid.UUID, list[Attachment]] = {}
    for attachment in ctx.db.scalars(
        select(Attachment)
        .where(
            Attachment.issue_id == issue.id,
            Attachment.comment_id.is_not(None),
            Attachment.state == "attached",
        )
        .order_by(Attachment.created_at)
    ):
        files.setdefault(attachment.comment_id, []).append(attachment)  # type: ignore[arg-type]
    writable = ctx.role in ("member", "admin")
    return [
        comment_out(c, users, files.get(c.id, []), ctx.actor, ctx.is_project_admin and writable)
        for c in comments
    ]


def _single(ctx: Ctx, comment: Comment) -> dict[str, Any]:
    ids = {comment.author_id, comment.deleted_by} | set(mentioned_user_ids(comment.body_md or ""))
    users = users_by_id(ctx.db, ids)
    files = ctx.db.scalars(
        select(Attachment).where(
            Attachment.comment_id == comment.id, Attachment.state == "attached"
        )
    ).all()
    return comment_out(comment, users, list(files), ctx.actor, ctx.is_project_admin)


def _notify(
    ctx: Ctx, issue: Issue, project: Project, comment: Comment, mentioned: set[uuid.UUID]
) -> None:
    payload = {
        "issue_key": issue_key(project, issue),
        "issue_title": issue.title,
        "actor_name": ctx.actor.display_name,
        "comment_id": str(comment.id),
    }
    # No ticket_issue_id here: a ticket's requester is not a member, so this path never
    # reaches them (they hear of public replies through tickets.on_comment_added).
    if mentioned:
        notify(
            ctx.db,
            ctx.settings,
            kind="mentioned",
            recipients=mentioned,
            actor_id=ctx.actor.user_id,
            project_id=project.id,
            issue_id=issue.id,
            payload=payload,
        )
    commenters = set(
        ctx.db.scalars(
            select(Comment.author_id).where(
                Comment.issue_id == issue.id, Comment.deleted_at.is_(None)
            )
        )
    )
    involved = ({issue.assignee_id, issue.reporter_id} | commenters) - mentioned
    notify(
        ctx.db,
        ctx.settings,
        kind="commented",
        recipients=involved,
        actor_id=ctx.actor.user_id,
        project_id=project.id,
        issue_id=issue.id,
        payload=payload,
    )


def add_comment(ctx: Ctx, body: str, is_internal: bool = False) -> dict[str, Any]:
    from app.services.tickets import on_comment_added

    issue: Issue = ctx.resource
    project = ctx.project
    assert project is not None
    require_live(issue)
    text = _body(body)
    mentioned = _check_mentions(ctx.db, project.id, text)
    comment = Comment(
        issue_id=issue.id, author_id=ctx.actor.user_id, body_md=text, is_internal=is_internal
    )
    ctx.db.add(comment)
    ctx.db.flush()
    claim_for_text(ctx, issue, comment.id, text)
    event(ctx.db, issue, ctx.actor.user_id, "comment_added", new={"comment_id": str(comment.id)})
    issue.updated_at = utcnow()
    _notify(ctx, issue, project, comment, mentioned)
    on_comment_added(ctx, project, issue, comment)
    ctx.db.flush()
    return _single(ctx, comment)


def edit_comment(ctx: Ctx, body: str) -> dict[str, Any]:
    comment, issue = ctx.resource
    project = ctx.project
    assert project is not None
    require_live(issue)
    if comment.deleted_at is not None:
        raise AppError("conflict", message="This comment was deleted.")
    if comment.author_id != ctx.actor.user_id:
        raise ctx.deny(403, "not_author")
    text = _body(body)
    before = mentioned_user_ids(comment.body_md)
    mentioned = _check_mentions(ctx.db, project.id, text)
    if text != comment.body_md:
        comment.body_md = text
        comment.edited_at = utcnow()
        claim_for_text(ctx, issue, comment.id, text)
        event(
            ctx.db, issue, ctx.actor.user_id, "comment_edited", new={"comment_id": str(comment.id)}
        )
        new_mentions = mentioned - before
        if new_mentions:
            notify(
                ctx.db,
                ctx.settings,
                kind="mentioned",
                recipients=new_mentions,
                actor_id=ctx.actor.user_id,
                project_id=project.id,
                issue_id=issue.id,
                payload={
                    "issue_key": issue_key(project, issue),
                    "issue_title": issue.title,
                    "actor_name": ctx.actor.display_name,
                    "comment_id": str(comment.id),
                },
            )
    ctx.db.flush()
    return _single(ctx, comment)


def delete_comment(ctx: Ctx) -> dict[str, Any]:
    comment, issue = ctx.resource
    require_live(issue)
    if comment.deleted_at is not None:
        return _single(ctx, comment)
    if comment.author_id != ctx.actor.user_id and not ctx.is_project_admin:
        raise ctx.deny(403, "not_author")
    comment.body_md = ""
    comment.deleted_at = utcnow()
    comment.deleted_by = ctx.actor.user_id
    detach_comment(ctx.db, comment.id, ctx.settings, ctx.actor.user_id)
    event(ctx.db, issue, ctx.actor.user_id, "comment_deleted", old={"comment_id": str(comment.id)})
    ctx.db.flush()
    return _single(ctx, comment)
