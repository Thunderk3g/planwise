"""Issues: create, read, edit by field with conflict detection, hide/restore, history and
filtered lists (architecture.md 5, 8)."""

from __future__ import annotations

import base64
import hashlib
import json
import uuid
from collections.abc import Sequence
from dataclasses import dataclass, field
from datetime import date, datetime
from typing import Any

from sqlalchemy import Select, and_, func, literal, select, tuple_
from sqlalchemy.orm import Session

from app.authz import Ctx, visible_project_ids
from app.config import Settings
from app.core.errors import AppError
from app.core.markdown import mentioned_user_ids, render
from app.core.rank import key_between
from app.core.session import Actor
from app.core.text import clean, clean_line, for_search, parse_issue_key
from app.models import (
    Issue,
    IssueEvent,
    IssueLabel,
    Label,
    Project,
    ProjectMember,
    Sprint,
    Status,
    User,
)
from app.services.common import field_error, user_brief, users_by_id, utcnow
from app.services.notify import notify
from app.services.projects import is_member
from app.services.workflow import label_out, lock_project
from app.templates import BY_KEY as TEMPLATES
from app.templates import strip_unchanged

MAX_TITLE = 255
MAX_TEXT = 100_000
PRIORITY_NAMES = {1: "Highest", 2: "High", 3: "Medium", 4: "Low", 5: "Lowest"}


def text_hash(value: str) -> str:
    return hashlib.sha256(value.encode("utf-8")).hexdigest()


def issue_key(project: Project, issue: Issue) -> str:
    return f"{project.key}-{issue.number}"


# --- serialising ----------------------------------------------------------------------
@dataclass
class Lookup:
    """Everything needed to describe a batch of issues, loaded in a few queries."""

    projects: dict[uuid.UUID, Project] = field(default_factory=dict)
    statuses: dict[uuid.UUID, Status] = field(default_factory=dict)
    users: dict[uuid.UUID, User] = field(default_factory=dict)
    labels: dict[uuid.UUID, list[Label]] = field(default_factory=dict)
    parents: dict[uuid.UUID, Issue] = field(default_factory=dict)
    members: dict[uuid.UUID, set[uuid.UUID]] = field(default_factory=dict)


def load_lookup(db: Session, issues: Sequence[Issue]) -> Lookup:
    lookup = Lookup()
    if not issues:
        return lookup
    project_ids = {i.project_id for i in issues}
    issue_ids = [i.id for i in issues]
    lookup.projects = {
        p.id: p for p in db.scalars(select(Project).where(Project.id.in_(project_ids)))
    }
    lookup.statuses = {
        s.id: s for s in db.scalars(select(Status).where(Status.project_id.in_(project_ids)))
    }
    lookup.users = users_by_id(
        db, {i.assignee_id for i in issues} | {i.reporter_id for i in issues}
    )
    for issue_id, label in db.execute(
        select(IssueLabel.issue_id, Label)
        .join(Label, Label.id == IssueLabel.label_id)
        .where(IssueLabel.issue_id.in_(issue_ids))
        .order_by(func.lower(Label.name))
    ):
        lookup.labels.setdefault(issue_id, []).append(label)
    parent_ids = {i.parent_id for i in issues if i.parent_id}
    if parent_ids:
        lookup.parents = {
            p.id: p for p in db.scalars(select(Issue).where(Issue.id.in_(parent_ids)))
        }
    for project_id, user_id in db.execute(
        select(ProjectMember.project_id, ProjectMember.user_id)
        .join(User, User.id == ProjectMember.user_id)
        .where(ProjectMember.project_id.in_(project_ids), User.is_active.is_(True))
    ):
        lookup.members.setdefault(project_id, set()).add(user_id)
    return lookup


def issue_out(issue: Issue, lookup: Lookup) -> dict[str, Any]:
    project = lookup.projects[issue.project_id]
    status = lookup.statuses[issue.status_id]
    assignee = lookup.users.get(issue.assignee_id) if issue.assignee_id else None
    parent = lookup.parents.get(issue.parent_id) if issue.parent_id else None
    assignee_out = user_brief(assignee)
    if assignee_out is not None:
        assignee_out["is_member"] = assignee.id in lookup.members.get(project.id, set())  # type: ignore[union-attr]
    return {
        "id": issue.id,
        "key": issue_key(project, issue),
        "number": issue.number,
        "project": {"id": project.id, "key": project.key, "name": project.name},
        "type": issue.type,
        "title": issue.title,
        "status": {"id": status.id, "name": status.name, "category": status.category},
        "priority": issue.priority,
        "assignee": assignee_out,
        "reporter": user_brief(lookup.users.get(issue.reporter_id)),
        "due_date": issue.due_date,
        "story_points": issue.story_points,
        "labels": [label_out(label) for label in lookup.labels.get(issue.id, [])],
        "parent": {"id": parent.id, "key": issue_key(project, parent), "title": parent.title}
        if parent
        else None,
        "sprint_id": issue.sprint_id,
        "rank": issue.rank,
        "created_at": issue.created_at,
        "updated_at": issue.updated_at,
        "resolved_at": issue.resolved_at,
        "deleted_at": issue.deleted_at,
    }


def issues_out(db: Session, issues: Sequence[Issue]) -> list[dict[str, Any]]:
    lookup = load_lookup(db, issues)
    return [issue_out(issue, lookup) for issue in issues]


def issue_detail(db: Session, issue: Issue) -> dict[str, Any]:
    lookup = load_lookup(db, [issue])
    out = issue_out(issue, lookup)
    mentioned = users_by_id(db, set(mentioned_user_ids(issue.description_md)))
    out.update(
        {
            "description_md": issue.description_md,
            "description_html": render(
                issue.description_md, {u.id: u.display_name for u in mentioned.values()}
            ),
            "description_hash": text_hash(issue.description_md),
            "template_key": issue.template_key,
            "deleted_by": user_brief(db.get(User, issue.deleted_by)) if issue.deleted_by else None,
        }
    )
    if issue.type == "epic":
        children = db.scalars(
            select(Issue)
            .where(Issue.parent_id == issue.id, Issue.deleted_at.is_(None))
            .order_by(Issue.number)
        ).all()
        out["children"] = issues_out(db, children)
    return out


# --- validation of IDs in request bodies (architecture.md 4.1) ----------------------------
def _status(db: Session, project_id: uuid.UUID, status_id: uuid.UUID) -> Status:
    status = db.get(Status, status_id)
    if status is None or status.project_id != project_id:
        raise field_error("status_id", "Choose a status from this project.")
    return status


def _assignee(db: Session, project_id: uuid.UUID, user_id: uuid.UUID | None) -> uuid.UUID | None:
    if user_id is not None and not is_member(db, project_id, user_id):
        raise field_error("assignee_id", "Choose someone who is a member of this project.")
    return user_id


def _parent(
    db: Session,
    project_id: uuid.UUID,
    parent_id: uuid.UUID | None,
    issue_type: str,
    own_id: uuid.UUID | None,
) -> uuid.UUID | None:
    if parent_id is None:
        return None
    parent = db.get(Issue, parent_id)
    if parent is None or parent.project_id != project_id or parent.deleted_at is not None:
        raise field_error("parent_id", "Choose an epic from this project.")
    if parent.type != "epic" or parent.id == own_id:
        raise field_error("parent_id", "Only an epic can contain other items.")
    if issue_type == "epic":
        raise field_error("parent_id", "An epic can't be inside another epic.")
    return parent.id


def _labels(db: Session, project_id: uuid.UUID, label_ids: list[uuid.UUID]) -> list[Label]:
    wanted = set(label_ids)
    labels = db.scalars(
        select(Label).where(Label.id.in_(wanted), Label.project_id == project_id)
    ).all()
    if len(labels) != len(wanted):
        raise field_error("label_ids", "Choose labels from this project.")
    return list(labels)


def _sprint(db: Session, project_id: uuid.UUID, sprint_id: uuid.UUID | None) -> uuid.UUID | None:
    if sprint_id is None:
        return None
    sprint = db.get(Sprint, sprint_id)
    if sprint is None or sprint.project_id != project_id:
        raise field_error("sprint_id", "Choose a sprint from this project.")
    if sprint.state == "completed":
        raise field_error(
            "sprint_id", "That sprint is finished. Choose a planned or active sprint."
        )
    return sprint.id


def _title(value: str) -> str:
    title = clean_line(value)
    if not title:
        raise field_error("title", "Give it a short title.")
    if len(title) > MAX_TITLE:
        raise field_error("title", f"Use at most {MAX_TITLE} characters.")
    return title


def _description(value: str | None) -> str:
    text = clean(value or "")
    if len(text.encode("utf-8")) > MAX_TEXT:
        raise field_error("description_md", "The description is too long (100 KB at most).")
    return text


def _search_body(template_key: str | None, description: str) -> str:
    return for_search(strip_unchanged(template_key, description))


def event(
    db: Session,
    issue: Issue,
    actor_id: uuid.UUID | None,
    kind: str,
    field_name: str | None = None,
    old: Any = None,
    new: Any = None,
) -> None:
    db.add(
        IssueEvent(
            project_id=issue.project_id,
            issue_id=issue.id,
            actor_id=actor_id,
            kind=kind,
            field=field_name,
            old_value=old,
            new_value=new,
        )
    )


def _payload(project: Project, issue: Issue, actor: Actor, **extra: Any) -> dict[str, Any]:
    return {
        "issue_key": issue_key(project, issue),
        "issue_title": issue.title,
        "actor_name": actor.display_name,
        **extra,
    }


def _settings(ctx: Ctx) -> Settings:
    return ctx.request.app.state.settings


def _notify_mentions(ctx: Ctx, issue: Issue, before: str, after: str) -> None:
    assert ctx.project is not None
    new_mentions = mentioned_user_ids(after) - mentioned_user_ids(before)
    if new_mentions:
        notify(
            ctx.db,
            _settings(ctx),
            kind="mentioned",
            recipients=new_mentions,
            actor_id=ctx.actor.user_id,
            project_id=ctx.project.id,
            issue_id=issue.id,
            payload=_payload(ctx.project, issue, ctx.actor, where="description"),
        )


# --- create -----------------------------------------------------------------------------
def create_issue(ctx: Ctx, data: dict[str, Any]) -> Issue:
    assert ctx.project is not None
    db = ctx.db
    project = lock_project(db, ctx.project.id)
    template_key = data.get("template_key")
    if template_key and template_key not in TEMPLATES:
        raise field_error("template_key", "Choose one of the templates.")
    issue_type = data.get("type") or (TEMPLATES[template_key].type if template_key else "task")
    title = _title(data.get("title") or "")
    description = _description(data.get("description_md"))
    if data.get("status_id"):
        status = _status(db, project.id, data["status_id"])
    else:
        status = db.scalars(
            select(Status)
            .where(Status.project_id == project.id)
            .order_by((Status.category != "todo"), Status.position)
            .limit(1)
        ).one()
    assignee_id = _assignee(db, project.id, data.get("assignee_id"))
    parent_id = _parent(db, project.id, data.get("parent_id"), issue_type, None)
    labels = _labels(db, project.id, data.get("label_ids") or [])
    sprint_id = _sprint(db, project.id, data.get("sprint_id"))

    number = project.next_issue_number
    project.next_issue_number = number + 1
    last_rank = db.scalar(select(func.max(Issue.rank)).where(Issue.project_id == project.id))
    issue = Issue(
        project_id=project.id,
        number=number,
        type=issue_type,
        template_key=template_key,
        title=title,
        description_md=description,
        search_body=_search_body(template_key, description),
        status_id=status.id,
        priority=data.get("priority") or 3,
        assignee_id=assignee_id,
        reporter_id=ctx.actor.user_id,
        due_date=data.get("due_date"),
        story_points=data.get("story_points"),
        parent_id=parent_id,
        sprint_id=sprint_id,
        rank=key_between(last_rank, None),
        resolved_at=utcnow() if status.category == "done" else None,
    )
    db.add(issue)
    db.flush()
    for label in labels:
        db.add(IssueLabel(project_id=project.id, issue_id=issue.id, label_id=label.id))
    event(
        db,
        issue,
        ctx.actor.user_id,
        "created",
        new={"title": title, "type": issue_type, "status": status.name},
    )
    db.flush()
    from app.services.attachments import claim_for_text

    claim_for_text(ctx, issue, None, description)
    if assignee_id:
        notify(
            db,
            _settings(ctx),
            kind="assigned",
            recipients=[assignee_id],
            actor_id=ctx.actor.user_id,
            project_id=project.id,
            issue_id=issue.id,
            payload=_payload(project, issue, ctx.actor),
        )
    _notify_mentions(ctx, issue, "", description)
    return issue


# --- edit -------------------------------------------------------------------------------
def _snapshot_user(db: Session, user_id: uuid.UUID | None) -> dict[str, Any] | None:
    if user_id is None:
        return None
    user = db.get(User, user_id)
    return {"id": str(user_id), "name": user.display_name if user else "Unknown"}


def _snapshot_issue(
    db: Session, project: Project, issue_id: uuid.UUID | None
) -> dict[str, Any] | None:
    if issue_id is None:
        return None
    other = db.get(Issue, issue_id)
    return (
        {"id": str(issue_id), "key": issue_key(project, other), "title": other.title}
        if other
        else None
    )


def _jsonable(value: Any) -> Any:
    if isinstance(value, date | datetime):
        return value.isoformat()
    if isinstance(value, uuid.UUID):
        return str(value)
    if isinstance(value, dict):
        return {k: _jsonable(v) for k, v in value.items()}
    if isinstance(value, list | tuple):
        return [_jsonable(v) for v in value]
    return value


def issue_by_key(db: Session, actor: Actor, key: str) -> Issue:
    """An issue the actor can see, by its key (for example in a filter)."""
    parsed = parse_issue_key(key)
    if parsed is None:
        raise field_error("key", "Use an item key like MKT-42.")
    issue = db.scalar(
        select(Issue)
        .join(Project, Project.id == Issue.project_id)
        .where(
            Project.key == parsed[0],
            Issue.number == parsed[1],
            Issue.project_id.in_(visible_project_ids(actor)),
        )
    )
    if issue is None:
        raise AppError("not_found")
    return issue


def require_live(issue: Issue) -> None:
    if issue.deleted_at is not None:
        raise AppError(
            "conflict", message="This item was deleted. A project admin can restore it first."
        )


def lock_issue(db: Session, issue: Issue) -> Issue:
    return db.execute(
        select(Issue)
        .where(Issue.id == issue.id)
        .with_for_update()
        .execution_options(populate_existing=True)
    ).scalar_one()


def update_issue(ctx: Ctx, data: dict[str, Any]) -> tuple[Issue, dict[str, Any]]:
    """Apply every field whose stored value still matches; report the rest as conflicts.

    Title and description are checked against the value the person started from
    (`title_base`, `description_base_hash`). Other fields are last-write-wins.
    """
    assert ctx.project is not None
    db = ctx.db
    project = ctx.project
    issue = lock_issue(db, ctx.resource)
    require_live(issue)
    actor_id = ctx.actor.user_id
    conflicts: dict[str, Any] = {}
    changed = False

    def record(field_name: str, old: Any, new: Any) -> None:
        nonlocal changed
        changed = True
        event(db, issue, actor_id, "field_changed", field_name, _jsonable(old), _jsonable(new))

    if "title" in data:
        new_title = _title(data["title"] or "")
        base = data.get("title_base")
        if base is not None and clean_line(base) != issue.title and new_title != issue.title:
            conflicts["title"] = issue.title
        elif new_title != issue.title:
            record("title", issue.title, new_title)
            issue.title = new_title

    if "description_md" in data:
        new_text = _description(data["description_md"])
        base_hash = data.get("description_base_hash")
        current = issue.description_md
        if base_hash and base_hash != text_hash(current) and new_text != current:
            conflicts["description_md"] = {"text": current, "hash": text_hash(current)}
        elif new_text != current:
            record("description", current, new_text)
            issue.description_md = new_text
            issue.search_body = _search_body(issue.template_key, new_text)
            from app.services.attachments import claim_for_text

            claim_for_text(ctx, issue, None, new_text)
            _notify_mentions(ctx, issue, current, new_text)

    if "type" in data and data["type"] and data["type"] != issue.type:
        new_type = data["type"]
        if new_type == "epic" and issue.parent_id:
            raise field_error("type", "Take it out of its epic before making it an epic.")
        if issue.type == "epic" and db.scalar(
            select(func.count()).select_from(Issue).where(Issue.parent_id == issue.id)
        ):
            raise field_error("type", "Move this epic's items out before changing its type.")
        record("type", issue.type, new_type)
        issue.type = new_type

    if "status_id" in data and data["status_id"] and data["status_id"] != issue.status_id:
        old_status = db.get(Status, issue.status_id)
        new_status = _status(db, project.id, data["status_id"])
        assert old_status is not None
        record(
            "status",
            {"id": old_status.id, "name": old_status.name},
            {"id": new_status.id, "name": new_status.name},
        )
        issue.status_id = new_status.id
        if new_status.category == "done" and old_status.category != "done":
            issue.resolved_at = utcnow()
        elif new_status.category != "done":
            issue.resolved_at = None
        notify(
            db,
            _settings(ctx),
            kind="status_changed",
            recipients=[issue.assignee_id, issue.reporter_id],
            actor_id=actor_id,
            project_id=project.id,
            issue_id=issue.id,
            payload=_payload(project, issue, ctx.actor, status=new_status.name),
        )

    if "priority" in data and data["priority"] and data["priority"] != issue.priority:
        record("priority", issue.priority, data["priority"])
        issue.priority = data["priority"]

    if "assignee_id" in data and data["assignee_id"] != issue.assignee_id:
        new_assignee = _assignee(db, project.id, data["assignee_id"])
        record("assignee", _snapshot_user(db, issue.assignee_id), _snapshot_user(db, new_assignee))
        issue.assignee_id = new_assignee
        if new_assignee:
            notify(
                db,
                _settings(ctx),
                kind="assigned",
                recipients=[new_assignee],
                actor_id=actor_id,
                project_id=project.id,
                issue_id=issue.id,
                payload=_payload(project, issue, ctx.actor),
            )

    if "due_date" in data and data["due_date"] != issue.due_date:
        record("due_date", issue.due_date, data["due_date"])
        issue.due_date = data["due_date"]

    if "story_points" in data and data["story_points"] != issue.story_points:
        record("story_points", issue.story_points, data["story_points"])
        issue.story_points = data["story_points"]

    if "parent_id" in data and data["parent_id"] != issue.parent_id:
        new_parent = _parent(db, project.id, data["parent_id"], issue.type, issue.id)
        record(
            "parent",
            _snapshot_issue(db, project, issue.parent_id),
            _snapshot_issue(db, project, new_parent),
        )
        issue.parent_id = new_parent

    if "sprint_id" in data and data["sprint_id"] != issue.sprint_id:
        new_sprint = _sprint(db, project.id, data["sprint_id"])
        old_sprint = db.get(Sprint, issue.sprint_id) if issue.sprint_id else None
        new_sprint_row = db.get(Sprint, new_sprint) if new_sprint else None
        record(
            "sprint",
            {"id": str(old_sprint.id), "name": old_sprint.name} if old_sprint else None,
            {"id": str(new_sprint_row.id), "name": new_sprint_row.name} if new_sprint_row else None,
        )
        issue.sprint_id = new_sprint

    if "label_ids" in data and data["label_ids"] is not None:
        new_labels = _labels(db, project.id, data["label_ids"])
        current = db.scalars(
            select(Label)
            .join(IssueLabel, IssueLabel.label_id == Label.id)
            .where(IssueLabel.issue_id == issue.id)
        ).all()
        if {label.id for label in current} != {label.id for label in new_labels}:
            record(
                "labels",
                sorted(lbl.name for lbl in current),
                sorted(lbl.name for lbl in new_labels),
            )
            db.query(IssueLabel).filter(IssueLabel.issue_id == issue.id).delete()
            for label in new_labels:
                db.add(IssueLabel(project_id=project.id, issue_id=issue.id, label_id=label.id))

    if changed:
        issue.updated_at = utcnow()
    db.flush()
    return issue, conflicts


def set_deleted(ctx: Ctx, deleted: bool) -> Issue:
    issue = lock_issue(ctx.db, ctx.resource)
    if deleted and issue.deleted_at is None:
        issue.deleted_at = utcnow()
        issue.deleted_by = ctx.actor.user_id
        event(ctx.db, issue, ctx.actor.user_id, "deleted")
    elif not deleted and issue.deleted_at is not None:
        issue.deleted_at = None
        issue.deleted_by = None
        event(ctx.db, issue, ctx.actor.user_id, "restored")
    issue.updated_at = utcnow()
    ctx.db.flush()
    return issue


def history(db: Session, issue: Issue) -> list[dict[str, Any]]:
    events = db.scalars(
        select(IssueEvent)
        .where(IssueEvent.issue_id == issue.id)
        .order_by(IssueEvent.created_at, IssueEvent.id)
    ).all()
    users = users_by_id(db, {e.actor_id for e in events})
    return [
        {
            "id": e.id,
            "kind": e.kind,
            "field": e.field,
            "old": e.old_value,
            "new": e.new_value,
            "actor": user_brief(users.get(e.actor_id)) if e.actor_id else None,
            "created_at": e.created_at,
        }
        for e in events
    ]


# --- lists ------------------------------------------------------------------------------
@dataclass
class IssueFilters:
    project_id: uuid.UUID | None = None
    status_ids: list[uuid.UUID] = field(default_factory=list)
    categories: list[str] = field(default_factory=list)
    assignee: str | None = None  # "me", "none" or a user ID
    reporter_me: bool = False
    label_ids: list[uuid.UUID] = field(default_factory=list)
    types: list[str] = field(default_factory=list)
    priorities: list[int] = field(default_factory=list)
    due_from: date | None = None
    due_to: date | None = None
    parent_id: uuid.UUID | None = None
    sprint: str | None = None  # "none", "active" or a sprint ID
    not_done: bool = False
    text: str | None = None  # free text (search); handled by app.services.search


SORTS: dict[str, tuple[Any, str]] = {
    "updated": (Issue.updated_at, "desc"),
    "created": (Issue.created_at, "desc"),
    "key": (Issue.number, "desc"),
    "priority": (Issue.priority, "asc"),
    "due": (func.coalesce(Issue.due_date, literal(date(9999, 12, 31))), "asc"),
    "title": (func.lower(Issue.title), "asc"),
    "status": (Status.position, "asc"),
    "rank": (Issue.rank, "asc"),
}


def _decode_value(sort: str, raw: Any) -> Any:
    if sort in ("updated", "created"):
        return datetime.fromisoformat(raw)
    if sort == "due":
        return date.fromisoformat(raw)
    return raw


def encode_cursor(sort: str, value: Any, issue_id: uuid.UUID) -> str:
    payload = json.dumps([sort, _jsonable(value), str(issue_id)])
    return base64.urlsafe_b64encode(payload.encode()).decode().rstrip("=")


def decode_cursor(cursor: str, sort: str) -> tuple[Any, uuid.UUID]:
    try:
        padded = cursor + "=" * (-len(cursor) % 4)
        name, value, issue_id = json.loads(base64.urlsafe_b64decode(padded))
        if name != sort:
            raise ValueError("sort changed")
        return _decode_value(sort, value), uuid.UUID(issue_id)
    except (ValueError, TypeError, json.JSONDecodeError) as exc:
        raise field_error("cursor", "This list changed. Reload the page.") from exc


def filtered(actor: Actor, filters: IssueFilters) -> Select[Any]:
    """Issues the actor may see, with the filters applied. Every list starts here."""
    query = (
        select(Issue)
        .join(Status, and_(Status.id == Issue.status_id, Status.project_id == Issue.project_id))
        .where(Issue.project_id.in_(visible_project_ids(actor)), Issue.deleted_at.is_(None))
    )
    if filters.project_id:
        query = query.where(Issue.project_id == filters.project_id)
    if filters.status_ids:
        query = query.where(Issue.status_id.in_(filters.status_ids))
    if filters.categories:
        query = query.where(Status.category.in_(filters.categories))
    if filters.not_done:
        query = query.where(Status.category != "done")
    if filters.assignee == "me":
        query = query.where(Issue.assignee_id == actor.user_id)
    elif filters.assignee == "none":
        query = query.where(Issue.assignee_id.is_(None))
    elif filters.assignee:
        try:
            query = query.where(Issue.assignee_id == uuid.UUID(filters.assignee))
        except ValueError as exc:
            raise field_error("assignee", "Choose a person.") from exc
    if filters.reporter_me:
        query = query.where(Issue.reporter_id == actor.user_id)
    if filters.label_ids:
        query = query.where(
            Issue.id.in_(
                select(IssueLabel.issue_id).where(IssueLabel.label_id.in_(filters.label_ids))
            )
        )
    if filters.types:
        query = query.where(Issue.type.in_(filters.types))
    if filters.priorities:
        query = query.where(Issue.priority.in_(filters.priorities))
    if filters.due_from:
        query = query.where(Issue.due_date >= filters.due_from)
    if filters.due_to:
        query = query.where(Issue.due_date <= filters.due_to)
    if filters.parent_id:
        query = query.where(Issue.parent_id == filters.parent_id)
    if filters.sprint == "none":
        query = query.where(Issue.sprint_id.is_(None))
    elif filters.sprint == "active":
        query = query.where(Issue.sprint_id.in_(select(Sprint.id).where(Sprint.state == "active")))
    elif filters.sprint:
        try:
            query = query.where(Issue.sprint_id == uuid.UUID(filters.sprint))
        except ValueError as exc:
            raise field_error("sprint", "Choose a sprint.") from exc
    return query


def list_issues(
    db: Session,
    actor: Actor,
    filters: IssueFilters,
    *,
    sort: str = "updated",
    cursor: str | None = None,
    limit: int = 50,
) -> dict[str, Any]:
    if sort not in SORTS:
        raise field_error("sort", "Choose a sort order from the list.")
    expression, direction = SORTS[sort]
    query = filtered(actor, filters)
    if cursor:
        value, last_id = decode_cursor(cursor, sort)
        left = tuple_(expression, Issue.id)
        right = tuple_(literal(value, type_=expression.type), literal(last_id, type_=Issue.id.type))
        query = query.where(left > right if direction == "asc" else left < right)
    order = (
        (expression.asc(), Issue.id.asc())
        if direction == "asc"
        else (expression.desc(), Issue.id.desc())
    )
    rows = db.execute(query.add_columns(expression).order_by(*order).limit(limit + 1)).all()
    page = rows[:limit]
    next_cursor = None
    if len(rows) > limit:
        last_issue, last_value = page[-1]
        next_cursor = encode_cursor(sort, last_value, last_issue.id)
    return {"items": issues_out(db, [row[0] for row in page]), "next_cursor": next_cursor}
