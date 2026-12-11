"""Projects and their members (architecture.md 4.1, A4, A5)."""

from __future__ import annotations

import re
import uuid
from collections.abc import Iterable, Sequence
from datetime import date
from typing import Any

from sqlalchemy import and_, func, select
from sqlalchemy.dialects.postgresql import insert
from sqlalchemy.orm import Session, aliased

from app.authz import Ctx, visible_project_ids
from app.core.errors import AppError
from app.core.session import Actor
from app.core.text import clean, clean_line
from app.models import (
    Issue,
    Phase,
    Project,
    ProjectGroup,
    ProjectMember,
    Sprint,
    Status,
    User,
)
from app.models.project import PROJECT_KEY_PATTERN
from app.services import clients
from app.services.common import (
    audit,
    field_error,
    invalid_input,
    user_brief,
    users_by_id,
    utcnow,
)

DEFAULT_STATUSES = (("To Do", "todo"), ("In Progress", "in_progress"), ("Done", "done"))
KEY_RE = re.compile(PROJECT_KEY_PATTERN)
# Project tabs an admin can switch off (Board, About and Settings are always there).
MODULES = (
    "tasks",
    "list",
    "gantt",
    "calendar",
    "timesheet",
    "bugs",
    "documents",
    "pages",
    "dashboard",
    "meetings",
)


def modules_of(project: Project) -> dict[str, bool]:
    stored = project.modules or {}
    return {name: bool(stored.get(name, True)) for name in MODULES}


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
        "owner_id": project.owner_id,
        "group_id": project.group_id,
        "start_date": project.start_date,
        "end_date": project.end_date,
        "is_strict": project.is_strict,
        "modules": modules_of(project),
        "template_key": project.template_key,
        "service_desk_enabled": project.service_desk_enabled,
        "role": role,
        "created_at": project.created_at,
        **extra,
    }


def project_progress(
    db: Session, project_ids: Iterable[uuid.UUID]
) -> dict[uuid.UUID, tuple[int, int]]:
    """(leaf tasks, finished leaf tasks) per project, in one query."""
    wanted = list(project_ids)
    if not wanted:
        return {}
    child = aliased(Issue)
    has_children = (
        select(child.id)
        .where(child.parent_task_id == Issue.id, child.deleted_at.is_(None))
        .exists()
    )
    rows = db.execute(
        select(
            Issue.project_id,
            func.count(),
            func.count().filter(Status.category == "done"),
        )
        .join(Status, and_(Status.id == Issue.status_id, Status.project_id == Issue.project_id))
        .where(Issue.project_id.in_(wanted), Issue.deleted_at.is_(None), ~has_children)
        .group_by(Issue.project_id)
    )
    return {project_id: (total, done) for project_id, total, done in rows}


def describe(db: Session, projects: Sequence[Project]) -> dict[uuid.UUID, dict[str, Any]]:
    """Owner, group, progress and phase count for a batch of projects, in a few queries."""
    if not projects:
        return {}
    ids = [p.id for p in projects]
    owners = users_by_id(db, {p.owner_id for p in projects})
    group_ids = {p.group_id for p in projects if p.group_id}
    groups = (
        {g.id: g for g in db.scalars(select(ProjectGroup).where(ProjectGroup.id.in_(group_ids)))}
        if group_ids
        else {}
    )
    progress = project_progress(db, ids)
    client_rows = clients.by_id(db, [p.client_id for p in projects])
    phases = dict(
        db.execute(
            select(Phase.project_id, func.count())
            .where(Phase.project_id.in_(ids))
            .group_by(Phase.project_id)
        ).all()
    )
    result = {}
    for project in projects:
        total, done = progress.get(project.id, (0, 0))
        group = groups.get(project.group_id) if project.group_id else None
        result[project.id] = {
            "owner": user_brief(owners.get(project.owner_id)) if project.owner_id else None,
            "group": {"id": group.id, "name": group.name} if group else None,
            "client": clients.brief(
                client_rows.get(project.client_id) if project.client_id else None
            ),
            "task_count": total,
            "done_count": done,
            "percent_complete": round(100 * done / total) if total else 0,
            "phase_count": phases.get(project.id, 0),
        }
    return result


def project_detail(db: Session, project: Project, role: str | None) -> dict[str, Any]:
    return project_out(project, role, **describe(db, [project])[project.id])


def check_project_dates(start: date | None, end: date | None) -> None:
    if start and end and end < start:
        raise field_error("end_date", "The end date must be on or after the start date.")


def _owner(db: Session, user_id: uuid.UUID | None) -> uuid.UUID | None:
    if user_id is None:
        return None
    user = db.get(User, user_id)
    if user is None or not user.is_active or user.is_requester:
        raise field_error("owner_id", "Choose an active Planwise user.")
    return user.id


def _group(db: Session, group_id: uuid.UUID | None) -> uuid.UUID | None:
    if group_id is not None and db.get(ProjectGroup, group_id) is None:
        raise field_error("group_id", "Choose a project group from the list.")
    return group_id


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
    owner_id: uuid.UUID | None = None,
    group_id: uuid.UUID | None = None,
    start_date: date | None = None,
    end_date: date | None = None,
    is_strict: bool = False,
    template_key: str | None = None,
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
        owner_id=_owner(db, owner_id) or actor_id,
        group_id=_group(db, group_id),
        start_date=start_date,
        end_date=end_date,
        is_strict=is_strict,
        template_key=template_key,
    )
    check_project_dates(start_date, end_date)
    db.add(project)
    db.flush()
    for position, (status_name, category) in enumerate(DEFAULT_STATUSES):
        db.add(
            Status(project_id=project.id, name=status_name, category=category, position=position)
        )
    if actor_id is not None:
        db.add(ProjectMember(project_id=project.id, user_id=actor_id, role="admin"))
    if project.owner_id is not None and project.owner_id != actor_id:
        db.add(ProjectMember(project_id=project.id, user_id=project.owner_id, role="admin"))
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
    rows = db.execute(query).all()
    extras = describe(db, [p for p, _role, _count in rows])
    return [
        project_out(p, "admin" if actor.is_admin else role, open_issues=count, **extras[p.id])
        for p, role, count in rows
    ]


def update_project(ctx: Ctx, changes: dict[str, Any]) -> dict[str, Any]:
    project = ctx.project
    assert project is not None
    # The name and the Done window have no empty value, so null is refused for them (it
    # used to end in an internal error).
    if "name" in changes:
        project.name = check_name(changes["name"] or "")
    if "description" in changes:
        project.description = clean(changes["description"] or "")[:2000]
    if "done_window_days" in changes:
        if changes["done_window_days"] is None:
            raise invalid_input("done_window_days", "Input should be a valid integer")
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
    if "owner_id" in changes:
        project.owner_id = _owner(ctx.db, changes["owner_id"])
    if "group_id" in changes:
        project.group_id = _group(ctx.db, changes["group_id"])
    if "start_date" in changes:
        project.start_date = changes["start_date"]
    if "end_date" in changes:
        project.end_date = changes["end_date"]
    check_project_dates(project.start_date, project.end_date)
    if "is_strict" in changes and changes["is_strict"] is not None:
        project.is_strict = bool(changes["is_strict"])
    if "client_id" in changes:
        project.client_id = clients.check(ctx.db, changes["client_id"])
    if changes.get("modules"):
        unknown = set(changes["modules"]) - set(MODULES)
        if unknown:
            raise field_error("modules", f"Unknown tab: {sorted(unknown)[0]}.")
        merged = dict(project.modules or {})
        merged.update({name: bool(on) for name, on in changes["modules"].items()})
        project.modules = merged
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
    return project_detail(ctx.db, project, ctx.role)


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
    return project_detail(ctx.db, project, ctx.role)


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
        raise field_error("user_id", "Choose an active Planwise user.")
    if user.is_requester:
        raise field_error("user_id", "Portal-only accounts can't join projects.")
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


def directory(
    db: Session, query: str | None, limit: int = 50, offset: int = 0
) -> tuple[list[dict[str, Any]], int]:
    """One page of active staff by name, and how many match in all.

    Portal-only accounts are left out of the page and of the total: they are never chosen
    in a people picker. The total lets a picker say that its list is cut, or fetch the
    remaining pages: without it, people after the first page could not be chosen and
    nothing said so.
    """
    matching = User.is_active.is_(True) & (User.account_type != "requester")
    if query and query.strip():
        like = f"%{query.strip().lower()}%"
        matching = matching & (
            func.lower(User.display_name).like(like) | func.lower(User.email).like(like)
        )
    total = db.scalar(select(func.count()).select_from(User).where(matching)) or 0
    # The id breaks ties, so people with the same name keep one order from page to page.
    stmt = select(User).where(matching).order_by(func.lower(User.display_name), User.id)
    people = [
        {"id": u.id, "display_name": u.display_name, "email": u.email}
        for u in db.scalars(stmt.offset(offset).limit(limit))
    ]
    return people, total


def touch(project: Project) -> None:
    project.updated_at = utcnow()


# --- project groups -------------------------------------------------------------------
def list_groups(db: Session, actor: Actor) -> list[dict[str, Any]]:
    """Every group, with how many of the projects the person can see are in it."""
    counts = dict(
        db.execute(
            select(Project.group_id, func.count())
            .where(Project.id.in_(visible_project_ids(actor)), Project.is_archived.is_(False))
            .group_by(Project.group_id)
        ).all()
    )
    groups = db.scalars(select(ProjectGroup).order_by(func.lower(ProjectGroup.name)))
    return [{"id": g.id, "name": g.name, "project_count": counts.get(g.id, 0)} for g in groups]


def create_group(db: Session, name: str) -> dict[str, Any]:
    value = check_name(name)
    if db.scalar(select(ProjectGroup.id).where(func.lower(ProjectGroup.name) == value.lower())):
        raise field_error("name", "There is already a group with that name.")
    group = ProjectGroup(name=value)
    db.add(group)
    db.flush()
    return {"id": group.id, "name": group.name, "project_count": 0}


def add_members(
    db: Session, project_id: uuid.UUID, user_ids: Iterable[uuid.UUID], role: str
) -> int:
    """Add people who are not yet members; existing members keep their role."""
    added = 0
    for user_id in user_ids:
        if db.get(ProjectMember, (project_id, user_id)) is None:
            db.add(ProjectMember(project_id=project_id, user_id=user_id, role=role))
            added += 1
    db.flush()
    return added
