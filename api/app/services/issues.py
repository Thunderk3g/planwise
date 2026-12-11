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
from decimal import Decimal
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
    CustomField,
    Issue,
    IssueDependency,
    IssueEvent,
    IssueFollower,
    IssueLabel,
    Label,
    Phase,
    Project,
    ProjectMember,
    Sprint,
    Status,
    TaskList,
    TimeLog,
    User,
)
from app.services.common import counted_time, field_error, user_brief, users_by_id, utcnow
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
    task_lists: dict[uuid.UUID, TaskList] = field(default_factory=dict)
    phases: dict[uuid.UUID, Phase] = field(default_factory=dict)
    subtasks: dict[uuid.UUID, tuple[int, int]] = field(default_factory=dict)  # total, done
    logged: dict[uuid.UUID, Decimal] = field(default_factory=dict)
    repeat_of: dict[uuid.UUID, str] = field(default_factory=dict)  # the finished item's key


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
    parent_ids = {i.parent_id for i in issues if i.parent_id} | {
        i.parent_task_id for i in issues if i.parent_task_id
    }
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
    list_ids = {i.task_list_id for i in issues if i.task_list_id}
    if list_ids:
        lookup.task_lists = {
            t.id: t for t in db.scalars(select(TaskList).where(TaskList.id.in_(list_ids)))
        }
        phase_ids = {t.phase_id for t in lookup.task_lists.values() if t.phase_id}
        if phase_ids:
            lookup.phases = {
                p.id: p for p in db.scalars(select(Phase).where(Phase.id.in_(phase_ids)))
            }
    for parent_id, total, done in db.execute(
        select(
            Issue.parent_task_id,
            func.count(),
            func.count().filter(Status.category == "done"),
        )
        .join(Status, and_(Status.id == Issue.status_id, Status.project_id == Issue.project_id))
        .where(Issue.parent_task_id.in_(issue_ids), Issue.deleted_at.is_(None))
        .group_by(Issue.parent_task_id)
    ):
        lookup.subtasks[parent_id] = (total, done)
    lookup.logged = dict(
        db.execute(
            select(TimeLog.issue_id, func.sum(TimeLog.hours))
            .where(TimeLog.issue_id.in_(issue_ids), counted_time())
            .group_by(TimeLog.issue_id)
        ).all()
    )
    # Copies made by a repeating task (automation.spawn_next records which one) (B-01).
    lookup.repeat_of = {
        issue_id: value["repeats"]
        for issue_id, value in db.execute(
            select(IssueEvent.issue_id, IssueEvent.new_value).where(
                IssueEvent.issue_id.in_(issue_ids),
                IssueEvent.field == "repeat",
                IssueEvent.new_value.has_key("repeats"),
            )
        )
    }
    return lookup


def _hours(value: Decimal | float | None) -> float | None:
    return None if value is None else float(value)


def issue_out(issue: Issue, lookup: Lookup) -> dict[str, Any]:
    project = lookup.projects[issue.project_id]
    status = lookup.statuses[issue.status_id]
    assignee = lookup.users.get(issue.assignee_id) if issue.assignee_id else None
    parent = lookup.parents.get(issue.parent_id) if issue.parent_id else None
    assignee_out = user_brief(assignee)
    if assignee_out is not None:
        assignee_out["is_member"] = assignee.id in lookup.members.get(project.id, set())  # type: ignore[union-attr]
    task_list = lookup.task_lists.get(issue.task_list_id) if issue.task_list_id else None
    phase = lookup.phases.get(task_list.phase_id) if task_list and task_list.phase_id else None
    parent_task = lookup.parents.get(issue.parent_task_id) if issue.parent_task_id else None
    sub_total, sub_done = lookup.subtasks.get(issue.id, (0, 0))
    if sub_total:
        percent = round(100 * sub_done / sub_total)
    else:
        percent = 100 if status.category == "done" else 0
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
        "start_date": issue.start_date,
        "estimate_hours": _hours(issue.estimate_hours),
        "logged_hours": _hours(lookup.logged.get(issue.id)) or 0.0,
        "task_list": {
            "id": task_list.id,
            "name": task_list.name,
            "phase": {"id": phase.id, "name": phase.name} if phase else None,
        }
        if task_list
        else None,
        "parent_task": {
            "id": parent_task.id,
            "key": issue_key(project, parent_task),
            "title": parent_task.title,
        }
        if parent_task
        else None,
        "subtasks": {"total": sub_total, "done": sub_done},
        "percent_complete": percent,
        "custom_fields": issue.custom_fields or {},
        "recurrence": issue.recurrence,
        "repeat_of": lookup.repeat_of.get(issue.id),
        "rank": issue.rank,
        "created_at": issue.created_at,
        "updated_at": issue.updated_at,
        "resolved_at": issue.resolved_at,
        "deleted_at": issue.deleted_at,
    }


def issues_out(db: Session, issues: Sequence[Issue]) -> list[dict[str, Any]]:
    lookup = load_lookup(db, issues)
    return [issue_out(issue, lookup) for issue in issues]


def _dependency_side(db: Session, issue: Issue, *, predecessors: bool) -> list[dict[str, Any]]:
    mine, other = (
        (IssueDependency.successor_id, IssueDependency.predecessor_id)
        if predecessors
        else (IssueDependency.predecessor_id, IssueDependency.successor_id)
    )
    rows = db.execute(
        select(Issue, Status, Project.key)
        .join(IssueDependency, other == Issue.id)
        .join(Status, Status.id == Issue.status_id)
        .join(Project, Project.id == Issue.project_id)
        .where(mine == issue.id, Issue.deleted_at.is_(None))
        .order_by(Issue.number)
    ).all()
    return [
        {
            "id": other_issue.id,
            "key": f"{key}-{other_issue.number}",
            "title": other_issue.title,
            "status": {"id": status.id, "name": status.name, "category": status.category},
            "start_date": other_issue.start_date,
            "due_date": other_issue.due_date,
        }
        for other_issue, status, key in rows
    ]


def _next_occurrence(db: Session, issue: Issue) -> dict[str, Any] | None:
    """The copy a finished repeating task created (automation.spawn_next records it on the
    copy's history), so the item's page and the board can say where it went."""
    project = db.get(Project, issue.project_id)
    if project is None:
        return None
    row = db.execute(
        select(Issue, Status.name)
        .join(IssueEvent, IssueEvent.issue_id == Issue.id)
        .join(Status, Status.id == Issue.status_id)
        .where(
            IssueEvent.project_id == issue.project_id,
            IssueEvent.field == "repeat",
            IssueEvent.new_value["repeats"].astext == issue_key(project, issue),
            Issue.deleted_at.is_(None),
        )
        .order_by(IssueEvent.created_at.desc())
        .limit(1)
    ).first()
    if row is None:
        return None
    following, status_name = row
    return {
        "key": issue_key(project, following),
        "due_date": following.due_date,
        "start_date": following.start_date,
        "status": status_name,
    }


def issue_detail(db: Session, issue: Issue, actor: Actor | None = None) -> dict[str, Any]:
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
            "next_occurrence": _next_occurrence(db, issue),
        }
    )
    if issue.type == "epic":
        children = db.scalars(
            select(Issue)
            .where(Issue.parent_id == issue.id, Issue.deleted_at.is_(None))
            .order_by(Issue.number)
        ).all()
        out["children"] = issues_out(db, children)
    subtasks = db.scalars(
        select(Issue)
        .where(Issue.parent_task_id == issue.id, Issue.deleted_at.is_(None))
        .order_by(Issue.number)
    ).all()
    out["subtask_items"] = issues_out(db, subtasks)
    out["blocked_by"] = _dependency_side(db, issue, predecessors=True)
    out["blocks"] = _dependency_side(db, issue, predecessors=False)
    follower_ids = set(
        db.scalars(select(IssueFollower.user_id).where(IssueFollower.issue_id == issue.id))
    )
    followers = users_by_id(db, follower_ids)  # type: ignore[arg-type]
    out["followers"] = sorted(
        (user_brief(u) for u in followers.values()),
        key=lambda u: u["display_name"].lower(),  # type: ignore[index]
    )
    out["is_following"] = bool(actor and actor.user_id in follower_ids)
    from app.services.tickets import ticket_out_for

    out["ticket"] = ticket_out_for(db, issue)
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


def _task_list(
    db: Session, project_id: uuid.UUID, task_list_id: uuid.UUID | None
) -> TaskList | None:
    if task_list_id is None:
        return None
    task_list = db.get(TaskList, task_list_id)
    if task_list is None or task_list.project_id != project_id:
        raise field_error("task_list_id", "Choose a task list from this project.")
    return task_list


def _parent_task(
    db: Session, project_id: uuid.UUID, parent_task_id: uuid.UUID | None, own: Issue | None
) -> Issue | None:
    """Sub-tasks go one level deep: the parent is a live task that is not itself a sub-task."""
    if parent_task_id is None:
        return None
    parent = db.get(Issue, parent_task_id)
    if parent is None or parent.project_id != project_id or parent.deleted_at is not None:
        raise field_error("parent_task_id", "Choose a task from this project.")
    if own is not None and parent.id == own.id:
        raise field_error("parent_task_id", "A task can't be its own sub-task.")
    if parent.type == "epic":
        raise field_error("parent_task_id", "An epic holds items through the Epic field instead.")
    if parent.parent_task_id is not None:
        raise field_error(
            "parent_task_id", "Sub-tasks go one level deep. Choose a task that isn't a sub-task."
        )
    if own is not None and db.scalar(
        select(func.count())
        .select_from(Issue)
        .where(Issue.parent_task_id == own.id, Issue.deleted_at.is_(None))
    ):
        raise field_error(
            "parent_task_id", "This task has sub-tasks of its own, so it can't become one."
        )
    return parent


def check_dates(project: Project, start: date | None, due: date | None) -> None:
    if start and due and due < start:
        raise field_error("due_date", "The due date must be on or after the start date.")
    if not project.is_strict:
        return
    for name, value in (("start_date", start), ("due_date", due)):
        if value is None:
            continue
        too_early = project.start_date is not None and value < project.start_date
        too_late = project.end_date is not None and value > project.end_date
        if too_early or too_late:
            first = f"{project.start_date:%d %b %Y}" if project.start_date else "the start"
            last = f"{project.end_date:%d %b %Y}" if project.end_date else "the end"
            raise field_error(
                name,
                f"This is a strict project: task dates must fall between {first} and {last}.",
            )


def _estimate(value: Any) -> Decimal | None:
    if value is None:
        return None
    number = Decimal(str(value)).quantize(Decimal("0.01"))
    if number < 0 or number > 9999:
        raise field_error("estimate_hours", "Enter between 0 and 9999 hours.")
    return number


RECUR_UNITS = ("day", "week", "month")


def _recurrence(value: dict[str, Any] | None) -> dict[str, Any] | None:
    if not value:
        return None
    unit = value.get("unit")
    if unit not in RECUR_UNITS:
        raise field_error("recurrence", "Repeat every day, week or month.")
    try:
        interval = int(value.get("interval") or 1)
        remaining = None if value.get("remaining") in (None, "") else int(value["remaining"])
    except (TypeError, ValueError) as exc:
        raise field_error("recurrence", "Enter whole numbers.") from exc
    if not 1 <= interval <= 365:
        raise field_error("recurrence", "Repeat every 1 to 365 days, weeks or months.")
    if remaining is not None and not 1 <= remaining <= 999:
        raise field_error("recurrence", "End after 1 to 999 more times, or leave it open.")
    return {"unit": unit, "interval": interval, "remaining": remaining}


def _field_value(definition: CustomField, raw: Any) -> Any:
    if raw is None or raw == "":
        return None
    if definition.kind == "number":
        try:
            number = float(raw)
        except (TypeError, ValueError) as exc:
            raise field_error("custom_fields", f"{definition.name}: enter a number.") from exc
        return int(number) if number.is_integer() else number
    if definition.kind == "date":
        try:
            return date.fromisoformat(str(raw)).isoformat()
        except ValueError as exc:
            raise field_error("custom_fields", f"{definition.name}: choose a date.") from exc
    text = clean_line(str(raw))[:500]
    if definition.kind == "select" and text not in definition.options:
        raise field_error("custom_fields", f"{definition.name}: choose one of the options.")
    return text or None


def _custom_fields(
    db: Session, project_id: uuid.UUID, current: dict[str, Any], changes: dict[str, Any]
) -> tuple[dict[str, Any], list[tuple[str, Any, Any]]]:
    """Merge changed custom field values into the stored ones; returns (values, changes)."""
    definitions = {
        str(f.id): f
        for f in db.scalars(select(CustomField).where(CustomField.project_id == project_id))
    }
    result = dict(current or {})
    changed: list[tuple[str, Any, Any]] = []
    for field_id, raw in changes.items():
        definition = definitions.get(str(field_id))
        if definition is None:
            raise field_error("custom_fields", "Choose a field from this project.")
        value = _field_value(definition, raw)
        old = result.get(str(field_id))
        if value is None:
            result.pop(str(field_id), None)
        else:
            result[str(field_id)] = value
        if old != value:
            changed.append((definition.name, old, value))
    return result, changed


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
def insert_issue(db: Session, project: Project, actor_id: uuid.UUID, data: dict[str, Any]) -> Issue:
    """Validate and insert one issue with its labels and "created" history entry.

    Needs no HTTP request, so the demo seed, project templates and repeating tasks use it
    too. The caller holds the project lock (`lock_project`), which serialises numbering.
    """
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
    parent_task = _parent_task(db, project.id, data.get("parent_task_id"), None)
    if parent_task is not None and issue_type == "epic":
        raise field_error("parent_task_id", "An epic can't be a sub-task.")
    task_list = _task_list(db, project.id, data.get("task_list_id"))
    task_list_id = task_list.id if task_list else None
    if task_list_id is None and parent_task is not None:
        task_list_id = parent_task.task_list_id  # a sub-task sits with its parent
    check_dates(project, data.get("start_date"), data.get("due_date"))
    custom_fields, _changes = _custom_fields(db, project.id, {}, data.get("custom_fields") or {})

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
        reporter_id=data.get("reporter_id") or actor_id,
        due_date=data.get("due_date"),
        story_points=data.get("story_points"),
        parent_id=parent_id,
        sprint_id=sprint_id,
        task_list_id=task_list_id,
        parent_task_id=parent_task.id if parent_task else None,
        start_date=data.get("start_date"),
        estimate_hours=_estimate(data.get("estimate_hours")),
        custom_fields=custom_fields,
        recurrence=_recurrence(data.get("recurrence")),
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
        actor_id,
        "created",
        new={"title": title, "type": issue_type, "status": status.name},
    )
    db.flush()
    return issue


def create_issue(ctx: Ctx, data: dict[str, Any]) -> Issue:
    assert ctx.project is not None
    db = ctx.db
    project = lock_project(db, ctx.project.id)
    issue = insert_issue(db, project, ctx.actor.user_id, data)
    from app.services import automation
    from app.services.attachments import claim_for_text

    claim_for_text(ctx, issue, None, issue.description_md)
    if issue.assignee_id:
        notify(
            db,
            _settings(ctx),
            kind="assigned",
            recipients=[issue.assignee_id],
            actor_id=ctx.actor.user_id,
            project_id=project.id,
            issue_id=issue.id,
            payload=_payload(project, issue, ctx.actor),
        )
    _notify_mentions(ctx, issue, "", issue.description_md)
    automation.run_rules(
        db,
        _settings(ctx),
        project,
        issue,
        "created",
        None,
        ctx.actor.user_id,
        ctx.actor.display_name,
    )
    db.flush()
    return issue


def apply_status(
    db: Session,
    settings: Settings,
    project: Project,
    issue: Issue,
    new_status: Status,
    actor_id: uuid.UUID | None,
    actor_name: str,
) -> None:
    """The one place a task's status changes, for edits and board moves alike: history,
    resolved time, notifications (assignee, reporter, followers), workflow rules, repeats."""
    old_status = db.get(Status, issue.status_id)
    assert old_status is not None
    event(
        db,
        issue,
        actor_id,
        "field_changed",
        "status",
        {"id": str(old_status.id), "name": old_status.name},
        {"id": str(new_status.id), "name": new_status.name},
    )
    issue.status_id = new_status.id
    finished = new_status.category == "done" and old_status.category != "done"
    if finished:
        issue.resolved_at = utcnow()
    elif new_status.category != "done":
        issue.resolved_at = None
    followers = db.scalars(
        select(IssueFollower.user_id).where(IssueFollower.issue_id == issue.id)
    ).all()
    notify(
        db,
        settings,
        kind="status_changed",
        recipients=[issue.assignee_id, issue.reporter_id, *followers],
        actor_id=actor_id,
        project_id=project.id,
        issue_id=issue.id,
        payload={
            "issue_key": issue_key(project, issue),
            "issue_title": issue.title,
            "actor_name": actor_name,
            "status": new_status.name,
        },
    )
    from app.services import automation, tickets

    tickets.on_status_changed(db, settings, project, issue, old_status, new_status, actor_id)
    automation.run_rules(
        db, settings, project, issue, "status_changed", new_status, actor_id, actor_name
    )
    if finished:
        automation.spawn_next(db, project, issue, actor_id)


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
    if data.get("status_id"):
        # A status change can need the project lock (a finished repeating task creates its
        # next copy). Board moves, sprint completion and status deletion take the project
        # lock first and then the item, so take them in the same order here: the other way
        # round, two such requests can wait on each other until Postgres ends one of them.
        lock_project(db, project.id)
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
        new_status = _status(db, project.id, data["status_id"])
        apply_status(
            db, _settings(ctx), project, issue, new_status, actor_id, ctx.actor.display_name
        )
        changed = True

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

    new_start = data.get("start_date", issue.start_date)
    new_due = data.get("due_date", issue.due_date)
    if new_start != issue.start_date or new_due != issue.due_date:
        check_dates(project, new_start, new_due)

    if "start_date" in data and data["start_date"] != issue.start_date:
        record("start_date", issue.start_date, data["start_date"])
        issue.start_date = data["start_date"]

    if "due_date" in data and data["due_date"] != issue.due_date:
        record("due_date", issue.due_date, data["due_date"])
        issue.due_date = data["due_date"]

    if "estimate_hours" in data:
        new_estimate = _estimate(data["estimate_hours"])
        if new_estimate != issue.estimate_hours:
            record("estimate_hours", _hours(issue.estimate_hours), _hours(new_estimate))
            issue.estimate_hours = new_estimate

    if "parent_task_id" in data and data["parent_task_id"] != issue.parent_task_id:
        new_parent_task = _parent_task(db, project.id, data["parent_task_id"], issue)
        if new_parent_task is not None and issue.type == "epic":
            raise field_error("parent_task_id", "An epic can't be a sub-task.")
        record(
            "parent_task",
            _snapshot_issue(db, project, issue.parent_task_id),
            _snapshot_issue(db, project, new_parent_task.id if new_parent_task else None),
        )
        issue.parent_task_id = new_parent_task.id if new_parent_task else None
        if new_parent_task is not None and "task_list_id" not in data:
            issue.task_list_id = new_parent_task.task_list_id

    if "task_list_id" in data and data["task_list_id"] != issue.task_list_id:
        new_list = _task_list(db, project.id, data["task_list_id"])
        old_list = db.get(TaskList, issue.task_list_id) if issue.task_list_id else None
        record(
            "task_list",
            {"id": str(old_list.id), "name": old_list.name} if old_list else None,
            {"id": str(new_list.id), "name": new_list.name} if new_list else None,
        )
        issue.task_list_id = new_list.id if new_list else None

    if data.get("custom_fields"):
        values, field_changes = _custom_fields(
            db, project.id, issue.custom_fields, data["custom_fields"]
        )
        for name, old, new in field_changes:
            record(name, old, new)
        if field_changes:
            issue.custom_fields = values

    if "recurrence" in data:
        new_recurrence = _recurrence(data["recurrence"])
        if new_recurrence != issue.recurrence:
            record("repeat", issue.recurrence, new_recurrence)
            issue.recurrence = new_recurrence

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
    task_list_id: uuid.UUID | None = None
    phase_id: uuid.UUID | None = None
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
    """The cursor comes back from the browser, so its value is checked like any other input:
    a wrong type must be a 422, not an error from the database."""
    if sort in ("updated", "created"):
        return datetime.fromisoformat(raw)
    if sort == "due":
        return date.fromisoformat(raw)
    wanted = int if sort in ("key", "priority", "status") else str
    if type(raw) is not wanted or (wanted is int and not -(2**31) <= raw < 2**31):
        raise ValueError("wrong type")
    if wanted is str and ("\x00" in raw or len(raw) > 1000):
        raise ValueError("not a value this list produced")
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
        return _decode_value(sort, value), uuid.UUID(str(issue_id))
    except (ValueError, TypeError, UnicodeDecodeError) as exc:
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
    if filters.task_list_id:
        query = query.where(Issue.task_list_id == filters.task_list_id)
    if filters.phase_id:
        query = query.where(
            Issue.task_list_id.in_(select(TaskList.id).where(TaskList.phase_id == filters.phase_id))
        )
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
