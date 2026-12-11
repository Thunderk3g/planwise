"""The activity log (admins only): who did what, newest first, across every project.

It reads the records Planwise already keeps, so nothing new is written per action:
- task history (issue_events): created, changed, moved, commented, files, deleted, restored;
- time entries (time_logs): time logged, and an admin's approval or rejection of it;
- the audit trail (audit_events): sign-in, invites, role changes, exports and other admin actions.
Nothing is deleted from these records, so the log goes back to the first day Planwise ran.
"""

from __future__ import annotations

import csv
import io
import uuid
from dataclasses import dataclass
from datetime import date, datetime, time, timedelta, tzinfo
from typing import Any

from sqlalchemy import Select, select
from sqlalchemy.orm import Session

from app.models import AuditEvent, Issue, IssueEvent, Project, TimeLog, User
from app.services.reports import BOM, safe_cell
from app.services.timelogs import work_time

PAGE_LIMIT = 500  # rows shown on the page
EXPORT_LIMIT = 50_000  # rows in a download

COLUMNS = ("When", "Who", "Project", "Item", "Area", "What happened")

_FIELD_LABEL = {
    "title": "the title",
    "description": "the description",
    "status": "the status",
    "assignee": "the assignee",
    "priority": "the priority",
    "due_date": "the due date",
    "labels": "the labels",
    "type": "the type",
    "parent": "the epic",
    "sprint": "the sprint",
    "story_points": "the story points",
    "start_date": "the start date",
    "estimate_hours": "the estimate (hours)",
    "task_list": "the task list",
    "parent_task": "the parent task",
    "repeat": "the repeat",
    "dependency": "a dependency",
    # Help desk tickets (docs/ticketing.md, docs/support-operations.md)
    "client": "the client",
    "level": "the support level",
    "satisfaction": "the satisfaction rating",
}
_PRIORITY = {1: "Highest", 2: "High", 3: "Medium", 4: "Low", 5: "Lowest"}


@dataclass
class Filters:
    user_id: uuid.UUID | None = None
    project_id: uuid.UUID | None = None
    start: date | None = None
    end: date | None = None


def _show(field: str | None, value: Any) -> str:
    if value is None or value == [] or value == "":
        return "none"
    if field == "priority" and isinstance(value, int):
        return _PRIORITY.get(value, str(value))
    if field == "repeat" and isinstance(value, dict):
        if value.get("repeats"):
            return f"repeat of {value['repeats']}"
        every = value.get("interval", 1)
        unit = value.get("unit", "")
        return f"every {unit}" if every == 1 else f"every {every} {unit}s"
    if isinstance(value, list):
        return ", ".join(_show(None, v) for v in value)
    if isinstance(value, dict):
        if value.get("key"):
            return f"{value['key']} {value.get('title') or ''}".strip()
        return str(value.get("name") or value.get("display_name") or "")
    return str(value)


def describe_event(kind: str, field: str | None, old: Any, new: Any) -> tuple[str, str]:
    """(area, what happened) for one task-history entry."""
    if kind == "created":
        return "Task", "Created the item"
    if kind == "deleted":
        return "Task", "Deleted the item"
    if kind == "restored":
        return "Task", "Restored the item"
    if kind.startswith("comment_"):
        verb = {"comment_added": "Commented", "comment_edited": "Edited a comment"}
        return "Comment", verb.get(kind, "Deleted a comment")
    if kind == "attachment_added":
        return "File", f"Attached {(new or {}).get('filename') or 'a file'}"
    if kind == "attachment_removed":
        return "File", f"Removed the file {(old or {}).get('filename') or ''}".strip()
    if kind == "sprint_carried_over":
        return "Task", f"Carried over to {_show('sprint', new)}"
    if kind == "field_changed":
        if field == "status":
            return "Status", f"Moved from {_show(field, old)} to {_show(field, new)}"
        if field == "description":
            return "Task", "Updated the description"
        if field == "title":
            return "Task", f"Renamed from “{_show(field, old)}” to “{_show(field, new)}”"
        if field == "dependency":
            if new:
                return "Task", f"Made it wait for {_show(None, new)}"
            return "Task", f"Removed the wait for {_show(None, old)}"
        label = _FIELD_LABEL.get(field or "", field or "a field")
        return "Task", f"Changed {label} from {_show(field, old)} to {_show(field, new)}"
    return "Task", kind.replace("_", " ").capitalize()


def describe_audit(action: str, details: dict[str, Any]) -> str:
    text = action.replace(".", " ").replace("_", " ")
    text = text[:1].upper() + text[1:]
    shown = [
        f"{key.replace('_', ' ')}: {', '.join(map(str, v)) if isinstance(v, list) else v}"
        for key, v in (details or {}).items()
        if v not in (None, "", [], {})
    ]
    return f"{text} ({'; '.join(shown)})" if shown else text


def _window(query: Select[Any], column: Any, filters: Filters, tz: tzinfo) -> Select[Any]:
    """Limit to the date range, read in the Planwise time zone (both ends included)."""
    if filters.start:
        query = query.where(column >= datetime.combine(filters.start, time.min, tz))
    if filters.end:
        after = datetime.combine(filters.end + timedelta(days=1), time.min, tz)
        query = query.where(column < after)
    return query


def activity(db: Session, filters: Filters, tz: tzinfo, limit: int = PAGE_LIMIT) -> dict[str, Any]:
    """The newest `limit` entries matching the filters, and whether there were more."""
    rows: list[dict[str, Any]] = []

    # Task history.
    query = (
        select(IssueEvent, Issue.number, Issue.title, Project.key, Project.name)
        .join(Issue, Issue.id == IssueEvent.issue_id)
        .join(Project, Project.id == IssueEvent.project_id)
        .order_by(IssueEvent.created_at.desc())
        .limit(limit + 1)
    )
    if filters.user_id:
        query = query.where(IssueEvent.actor_id == filters.user_id)
    if filters.project_id:
        query = query.where(IssueEvent.project_id == filters.project_id)
    for event, number, title, key, name in db.execute(
        _window(query, IssueEvent.created_at, filters, tz)
    ):
        area, what = describe_event(event.kind, event.field, event.old_value, event.new_value)
        rows.append(
            {
                "id": f"e-{event.id}",
                "at": event.created_at,
                "actor_id": event.actor_id,
                "project": {"key": key, "name": name},
                "item": {"key": f"{key}-{number}", "title": title},
                "area": area,
                "what": what,
            }
        )

    # Time logged, and approval decisions on it.
    for column, who, decided in (
        (TimeLog.created_at, TimeLog.user_id, False),
        (TimeLog.decided_at, TimeLog.decided_by, True),
    ):
        query = (
            select(TimeLog, Issue.number, Issue.title, Project.key, Project.name)
            .join(Issue, Issue.id == TimeLog.issue_id)
            .join(Project, Project.id == TimeLog.project_id)
            .where(column.is_not(None))
            .order_by(column.desc())
            .limit(limit + 1)
        )
        if decided:
            query = query.where(TimeLog.approval != "pending")
        if filters.user_id:
            query = query.where(who == filters.user_id)
        if filters.project_id:
            query = query.where(TimeLog.project_id == filters.project_id)
        for log, number, title, key, name in db.execute(_window(query, column, filters, tz)):
            hours = f"{float(log.hours):g} h"
            if log.start_time is not None:
                hours += f" ({work_time(log)})"
            if decided:
                verb = "Approved" if log.approval == "approved" else "Rejected"
                what = f"{verb} {hours} logged by {{person}} for {log.log_date}"
                at, actor = log.decided_at, log.decided_by
            else:
                what, at, actor = f"Logged {hours} for {log.log_date}", log.created_at, log.user_id
            rows.append(
                {
                    "id": f"t{'d' if decided else ''}-{log.id}",
                    "at": at,
                    "actor_id": actor,
                    "project": {"key": key, "name": name},
                    "item": {"key": f"{key}-{number}", "title": title},
                    "area": "Time",
                    "what": what,
                    "target_user_id": log.user_id if decided else None,
                }
            )

    # Admin and security actions.
    query = (
        select(AuditEvent, Project.key, Project.name)
        .outerjoin(
            Project,
            (AuditEvent.target_type == "project") & (Project.id == AuditEvent.target_id),
        )
        .order_by(AuditEvent.created_at.desc())
        .limit(limit + 1)
    )
    if filters.user_id:
        query = query.where(AuditEvent.actor_id == filters.user_id)
    if filters.project_id:
        query = query.where(
            AuditEvent.target_type == "project", AuditEvent.target_id == filters.project_id
        )
    for entry, key, name in db.execute(_window(query, AuditEvent.created_at, filters, tz)):
        rows.append(
            {
                "id": f"a-{entry.id}",
                "at": entry.created_at,
                "actor_id": entry.actor_id,
                "project": {"key": key, "name": name} if key else None,
                "item": None,
                "area": "Admin",
                "what": describe_audit(entry.action, entry.details),
            }
        )

    rows.sort(key=lambda row: (row["at"], row["id"]), reverse=True)
    more = len(rows) > limit
    rows = rows[:limit]
    wanted = {r["actor_id"] for r in rows} | {r.get("target_user_id") for r in rows}
    users = {u.id: u for u in db.scalars(select(User).where(User.id.in_(wanted - {None})))}
    for row in rows:
        user = users.get(row.pop("actor_id"))
        row["actor"] = {"id": user.id, "display_name": user.display_name} if user else None
        target = users.get(row.pop("target_user_id", None))  # type: ignore[arg-type]
        if "{person}" in row["what"]:
            person = target.display_name if target else "someone"
            row["what"] = row["what"].replace("{person}", person)
    return {"entries": rows, "more": more, "limit": limit}


def _table(log: dict[str, Any], tz: tzinfo) -> list[list[Any]]:
    return [
        [
            f"{entry['at'].astimezone(tz):%Y-%m-%d %H:%M}",
            entry["actor"]["display_name"] if entry["actor"] else "Planwise",
            entry["project"]["name"] if entry["project"] else "",
            f"{entry['item']['key']} {entry['item']['title']}" if entry["item"] else "",
            entry["area"],
            entry["what"],
        ]
        for entry in log["entries"]
    ]


def to_csv(log: dict[str, Any], tz: tzinfo) -> str:
    buffer = io.StringIO()
    writer = csv.writer(buffer)
    writer.writerow(COLUMNS)
    for row in _table(log, tz):
        writer.writerow([safe_cell(cell) for cell in row])
    return BOM + buffer.getvalue()


def to_xlsx(log: dict[str, Any], tz: tzinfo) -> bytes:
    from app.services.xlsx import workbook

    return workbook("Activity log", COLUMNS, _table(log, tz))
