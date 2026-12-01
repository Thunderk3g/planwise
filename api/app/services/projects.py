"""Projects and their members (architecture.md 4.1, A4, A5)."""

from __future__ import annotations

import re
import uuid
from typing import Any

from sqlalchemy import and_, func, select
from sqlalchemy.dialects.postgresql import insert
from sqlalchemy.orm import Session

from app.authz import Ctx, visible_project_ids
from app.core.errors import AppError
from app.core.session import Actor
from app.core.text import clean, clean_line
from app.models import Issue, Project, ProjectMember, Sprint, Status, User
from app.models.project import PROJECT_KEY_PATTERN
from app.services.common import audit, field_error, utcnow

DEFAULT_STATUSES = (("To Do", "todo"), ("In Progress", "in_progress"), ("Done", "done"))
KEY_RE = re.compile(PROJECT_KEY_PATTERN)


def project_out(project: Project, role: str | None, **extra: Any) -> dict[str, Any]:
    return {
        "id": project.id,
        "key": project.key,
        "name": project.name,
        "description": project.description,
        "is_archived": project.is_archived,
        "sprints_enabled": project.sprints_enabled,
        "story_points_enabled": project.story_points_enabled,
        "done_window_days": project.done_window_days,
        "role": role,
        "created_at": project.created_at,
        **extra,
    }


def check_name(name: str, field: str = "name", max_length: int = 80) -> str:
    value = clean_line(name)
    if not value:
        raise field_error(field, "Enter a name.")
    if len(value) > max_length:
        raise field_error(field, f"Use at most {max_length} characters.")
    return value


def create_project(
    db: Session,
    actor_id: uuid.UUID | None,
    key: str,
    name: str,
    description: str = "",
    *,
    ip: str | None = None,
) -> Project:
    key = key.strip().upper()
    if not KEY_RE.match(key):
        raise field_error(
            "key",
            "Use 2 to 10 capital letters or digits, starting with a letter (for example MKT).",
        )
    if db.scalar(select(Project.id).where(Project.key == key)):
        raise AppError("conflict", message=f"A project with the key {key} already exists.")
    project = Project(
        key=key,
        name=check_name(name),
        description=clean(description)[:2000],
        created_by=actor_id,
    )
    db.add(project)
    db.flush()
    for position, (status_name, category) in enumerate(DEFAULT_STATUSES):
        db.add(
            Status(project_id=project.id, name=status_name, category=category, position=position)
        )
    if actor_id is not None:
        db.add(ProjectMember(project_id=project.id, user_id=actor_id, role="admin"))
    audit(
        db,
        actor_id,
        "project.created",
        target_type="project",
        target_id=project.id,
        ip=ip,
        details={"key": key},
    )
    db.flush()
    return project


def list_projects(db: Session, actor: Actor, include_archived: bool) -> list[dict[str, Any]]:
    open_issues = (
        select(func.count())
        .select_from(Issue)
        .join(Status, and_(Status.id == Issue.status_id, Status.project_id == Issue.project_id))
        .where(
            Issue.project_id == Project.id,
            Issue.deleted_at.is_(None),
            Status.category != "done",
        )
        .scalar_subquery()
    )
    query = (
        select(Project, ProjectMember.role, open_issues)
        .outerjoin(
            ProjectMember,
            and_(ProjectMember.project_id == Project.id, ProjectMember.user_id == actor.user_id),
        )
        .where(Project.id.in_(visible_project_ids(actor)))
        .order_by(Project.is_archived, func.lower(Project.name))
    )
    if not include_archived:
        query = query.where(Project.is_archived.is_(False))
    return [
        project_out(p, "admin" if actor.is_admin else role, open_issues=count)
        for p, role, count in db.execute(query)
    ]


def update_project(ctx: Ctx, changes: dict[str, Any]) -> dict[str, Any]:
    project = ctx.project
    assert project is not None
    if "name" in changes:
        project.name = check_name(changes["name"])
    if "description" in changes:
        project.description = clean(changes["description"] or "")[:2000]
    if "done_window_days" in changes:
        project.done_window_days = int(changes["done_window_days"])
    if "story_points_enabled" in changes:
        project.story_points_enabled = bool(changes["story_points_enabled"])
    if "sprints_enabled" in changes:
        enabled = bool(changes["sprints_enabled"])
        if not enabled and ctx.db.scalar(
            select(Sprint.id).where(Sprint.project_id == project.id, Sprint.state == "active")
        ):
            raise AppError(
                "conflict",
                message="Complete the active sprint before turning sprints off.",
            )
        project.sprints_enabled = enabled
    audit(
        ctx.db,
        ctx.actor.user_id,
        "project.updated",
        target_type="project",
        target_id=project.id,
        ip=ctx.ip,
        details={"fields": sorted(changes)},
    )
    ctx.db.flush()
    return project_out(project, ctx.role)


def set_archived(ctx: Ctx, archived: bool) -> dict[str, Any]:
    project = ctx.project
    assert project is not None
    project.is_archived = archived
    audit(
        ctx.db,
        ctx.actor.user_id,
        "project.archived" if archived else "project.unarchived",
        target_type="project",
        target_id=project.id,
        ip=ctx.ip,
    )
    ctx.db.flush()
    return project_out(project, ctx.role)


# --- members ------------------------------------------------------------------------
def member_out(user: User, role: str) -> dict[str, Any]:
    return {
        "user": {
            "id": user.id,
            "display_name": user.display_name,
            "email": user.email,
            "is_active": user.is_active,
            "is_admin": user.is_admin,
        },
        "role": role,
    }


def list_members(db: Session, project_id: uuid.UUID) -> list[dict[str, Any]]:
    rows = db.execute(
        select(User, ProjectMember.role)
        .join(ProjectMember, ProjectMember.user_id == User.id)
        .where(ProjectMember.project_id == project_id)
        .order_by(func.lower(User.display_name))
    )
    return [member_out(user, role) for user, role in rows]


def is_member(db: Session, project_id: uuid.UUID, user_id: uuid.UUID) -> bool:
    return bool(
        db.scalar(
            select(ProjectMember.user_id)
            .join(User, User.id == ProjectMember.user_id)
            .where(
                ProjectMember.project_id == project_id,
                ProjectMember.user_id == user_id,
                User.is_active.is_(True),
            )
        )
    )


def set_member(ctx: Ctx, user_id: uuid.UUID, role: str) -> dict[str, Any]:
    project = ctx.project
    assert project is not None
    user = ctx.db.get(User, user_id)
    if user is None or not user.is_active:
        raise field_error("user_id", "Choose an active TaskHub user.")
    previous = ctx.db.scalar(
        select(ProjectMember.role).where(
            ProjectMember.project_id == project.id, ProjectMember.user_id == user_id
        )
    )
    ctx.db.execute(
        insert(ProjectMember)
        .values(project_id=project.id, user_id=user_id, role=role)
        .on_conflict_do_update(
            index_elements=[ProjectMember.project_id, ProjectMember.user_id], set_={"role": role}
        )
    )
    audit(
        ctx.db,
        ctx.actor.user_id,
        "member.added" if previous is None else "member.role_changed",
        target_type="user",
        target_id=user_id,
        ip=ctx.ip,
        details={"project": project.key, "from": previous, "to": role},
    )
    return member_out(user, role)


def remove_member(ctx: Ctx, user_id: uuid.UUID) -> None:
    project = ctx.project
    assert project is not None
    member = ctx.db.get(ProjectMember, (project.id, user_id))
    if member is None:
        raise AppError("not_found", message="That person isn't a member of this project.")
    ctx.db.delete(member)
    audit(
        ctx.db,
        ctx.actor.user_id,
        "member.removed",
        target_type="user",
        target_id=user_id,
        ip=ctx.ip,
        details={"project": project.key, "role": member.role},
    )


def directory(db: Session, query: str | None, limit: int = 50) -> list[dict[str, Any]]:
    stmt = select(User).where(User.is_active.is_(True)).order_by(func.lower(User.display_name))
    if query:
        like = f"%{query.strip().lower()}%"
        stmt = stmt.where(
            func.lower(User.display_name).like(like) | func.lower(User.email).like(like)
        )
    return [
        {"id": u.id, "display_name": u.display_name, "email": u.email}
        for u in db.scalars(stmt.limit(limit))
    ]


def touch(project: Project) -> None:
    project.updated_at = utcnow()
