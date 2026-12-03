"""Workflow rules and repeating tasks.

Both run inside the request that caused them, from the one status-change path
(`issues.apply_status`) and from `issues.create_issue`. There is no scheduler: a repeating
task creates its next occurrence at the moment it is finished.
"""

from __future__ import annotations

import calendar
import uuid
from datetime import date, timedelta
from typing import Any

from sqlalchemy import select
from sqlalchemy.orm import Session

from app.config import Settings
from app.models import Issue, IssueLabel, Project, Status, User, WorkflowRule
from app.services.issues import event, insert_issue, issue_key
from app.services.notify import notify
from app.services.projects import is_member
from app.services.workflow import lock_project


def run_rules(
    db: Session,
    settings: Settings,
    project: Project,
    issue: Issue,
    trigger: str,
    status: Status | None,
    actor_id: uuid.UUID | None,
    actor_name: str,
) -> int:
    """Apply the project's active rules for this trigger. Returns how many fired."""
    rules = db.scalars(
        select(WorkflowRule)
        .where(
            WorkflowRule.project_id == project.id,
            WorkflowRule.trigger == trigger,
            WorkflowRule.is_active.is_(True),
        )
        .order_by(WorkflowRule.created_at)
    ).all()
    fired = 0
    for rule in rules:
        if trigger == "status_changed" and rule.to_status_id not in (
            None,
            status.id if status else None,
        ):
            continue
        current = db.get(Status, issue.status_id)
        payload: dict[str, Any] = {
            "issue_key": issue_key(project, issue),
            "issue_title": issue.title,
            "actor_name": actor_name,
            "status": current.name if current else "",
            "rule": rule.name,
        }
        if rule.action == "notify_user" and rule.action_user_id:
            notify(
                db,
                settings,
                kind="status_changed",
                recipients=[rule.action_user_id],
                actor_id=actor_id,
                project_id=project.id,
                issue_id=issue.id,
                payload=payload,
            )
        elif rule.action == "assign_user" and rule.action_user_id:
            if rule.action_user_id == issue.assignee_id or not is_member(
                db, project.id, rule.action_user_id
            ):
                continue
            old = db.get(User, issue.assignee_id) if issue.assignee_id else None
            new = db.get(User, rule.action_user_id)
            event(
                db,
                issue,
                actor_id,
                "field_changed",
                "assignee",
                {"id": str(old.id), "name": old.display_name} if old else None,
                {"id": str(new.id), "name": new.display_name, "rule": rule.name} if new else None,
            )
            issue.assignee_id = rule.action_user_id
            notify(
                db,
                settings,
                kind="assigned",
                recipients=[rule.action_user_id],
                actor_id=actor_id,
                project_id=project.id,
                issue_id=issue.id,
                payload=payload,
            )
        elif rule.action == "set_priority" and rule.action_priority:
            if rule.action_priority == issue.priority:
                continue
            event(
                db,
                issue,
                actor_id,
                "field_changed",
                "priority",
                issue.priority,
                rule.action_priority,
            )
            issue.priority = rule.action_priority
        else:
            continue
        fired += 1
    return fired


def shift(day: date | None, unit: str, interval: int) -> date | None:
    if day is None:
        return None
    if unit == "day":
        return day + timedelta(days=interval)
    if unit == "week":
        return day + timedelta(weeks=interval)
    month = day.month - 1 + interval
    year = day.year + month // 12
    month = month % 12 + 1
    return date(year, month, min(day.day, calendar.monthrange(year, month)[1]))


def spawn_next(
    db: Session, project: Project, issue: Issue, actor_id: uuid.UUID | None
) -> Issue | None:
    """A finished repeating task creates its next occurrence, with its dates moved on."""
    rule = issue.recurrence
    if not rule:
        return None
    remaining = rule.get("remaining")
    if remaining is not None and remaining <= 0:
        return None
    unit, interval = rule["unit"], int(rule.get("interval") or 1)
    locked = lock_project(db, project.id)
    label_ids = list(db.scalars(select(IssueLabel.label_id).where(IssueLabel.issue_id == issue.id)))
    next_rule = {
        "unit": unit,
        "interval": interval,
        "remaining": None if remaining is None else remaining - 1,
    }
    if next_rule["remaining"] == 0:
        next_rule = None  # type: ignore[assignment]

    def within(day: date | None) -> date | None:
        """In a strict project, a date pushed past the project's end is left empty."""
        if day is None or not project.is_strict:
            return day
        if project.start_date and day < project.start_date:
            return None
        if project.end_date and day > project.end_date:
            return None
        return day

    next_start = within(shift(issue.start_date, unit, interval))
    next_due = within(shift(issue.due_date, unit, interval))
    if next_start and next_due and next_due < next_start:
        next_start = None
    following = insert_issue(
        db,
        locked,
        actor_id or issue.reporter_id,
        {
            "type": issue.type,
            "title": issue.title,
            "description_md": issue.description_md,
            "priority": issue.priority,
            "assignee_id": issue.assignee_id
            if issue.assignee_id and is_member(db, project.id, issue.assignee_id)
            else None,
            "reporter_id": issue.reporter_id,
            "label_ids": label_ids,
            "task_list_id": issue.task_list_id,
            "parent_task_id": issue.parent_task_id,
            "start_date": next_start,
            "due_date": next_due,
            "estimate_hours": issue.estimate_hours,
            "custom_fields": issue.custom_fields,
            "recurrence": next_rule,
        },
    )
    issue.recurrence = None  # the new occurrence carries the repeat forward
    event(
        db,
        following,
        actor_id,
        "field_changed",
        "repeat",
        None,
        {"repeats": issue_key(project, issue)},
    )
    return following
