"""Project templates, kept in code (like the issue templates in app/templates.py), and the
builder that turns one into phases, task lists, tasks, sub-tasks and dependencies.

The demo seed uses the same builder, so a project made from the gallery and a seeded
project are built by the same code and go through the same checks.
"""

from __future__ import annotations

import uuid
from datetime import date, timedelta
from typing import Any

from sqlalchemy.orm import Session

from app.models import Issue, IssueDependency, Project
from app.services.issues import insert_issue
from app.services.planning import insert_phase, insert_task_list
from app.services.workflow import lock_project


def T(
    title: str, start: int, days: int, estimate: float | None = None, **extra: Any
) -> dict[str, Any]:
    """One task: `start` is the day offset inside its phase, `days` its length."""
    return {"title": title, "start": start, "days": days, "estimate": estimate, **extra}


TEMPLATES: dict[str, dict[str, Any]] = {
    "product-launch": {
        "name": "Product launch",
        "summary": "Plan, build and announce a new product in three phases.",
        "phases": [
            {
                "name": "Plan",
                "days": 10,
                "lists": [
                    {
                        "name": "Research",
                        "tasks": [
                            T("Interview five customers", 0, 4, 12, priority=2),
                            T("Review competitor pricing", 1, 3, 6),
                            T(
                                "Write the launch brief",
                                4,
                                3,
                                8,
                                after=["Interview five customers"],
                            ),
                        ],
                    },
                    {
                        "name": "Budget and approvals",
                        "tasks": [
                            T("Draft the launch budget", 6, 3, 6, after=["Write the launch brief"]),
                            T(
                                "Get sign-off from finance",
                                8,
                                2,
                                2,
                                after=["Draft the launch budget"],
                            ),
                        ],
                    },
                ],
            },
            {
                "name": "Build",
                "days": 15,
                "lists": [
                    {
                        "name": "Content",
                        "tasks": [
                            T(
                                "Write the product page",
                                0,
                                5,
                                16,
                                subtasks=["Headline and summary", "Feature list", "Pricing table"],
                            ),
                            T("Record the demo video", 3, 5, 12),
                            T("Prepare the press kit", 6, 4, 8, after=["Write the product page"]),
                        ],
                    },
                    {
                        "name": "Readiness",
                        "tasks": [
                            T("Train the support team", 8, 3, 6),
                            T("Test the sign-up flow", 10, 3, 8, type="bug", priority=2),
                            T(
                                "Final review with the leads",
                                13,
                                2,
                                3,
                                after=["Prepare the press kit"],
                            ),
                        ],
                    },
                ],
            },
            {
                "name": "Launch",
                "days": 7,
                "lists": [
                    {
                        "name": "Launch week",
                        "tasks": [
                            T("Send the announcement email", 0, 1, 2, priority=1),
                            T("Publish social posts", 0, 3, 4),
                            T("Watch sign-ups and fix problems", 1, 5, 10),
                            T(
                                "Write the launch report",
                                5,
                                2,
                                4,
                                after=["Watch sign-ups and fix problems"],
                            ),
                        ],
                    },
                ],
            },
        ],
    },
    "software-release": {
        "name": "Software release",
        "summary": "Design, build, test and ship one release.",
        "phases": [
            {
                "name": "Design",
                "days": 8,
                "lists": [
                    {
                        "name": "Requirements",
                        "tasks": [
                            T("Collect requirements from the teams", 0, 3, 8),
                            T(
                                "Write the specification",
                                2,
                                4,
                                12,
                                after=["Collect requirements from the teams"],
                            ),
                            T(
                                "Review the specification",
                                6,
                                2,
                                4,
                                after=["Write the specification"],
                            ),
                        ],
                    },
                ],
            },
            {
                "name": "Build",
                "days": 14,
                "lists": [
                    {
                        "name": "Backend",
                        "tasks": [
                            T(
                                "Build the data model",
                                0,
                                4,
                                16,
                                subtasks=["Tables and migrations", "Access rules"],
                            ),
                            T("Build the API", 3, 7, 28, after=["Build the data model"]),
                        ],
                    },
                    {
                        "name": "Frontend",
                        "tasks": [
                            T("Build the screens", 4, 8, 32),
                            T("Connect the screens to the API", 10, 4, 12, after=["Build the API"]),
                        ],
                    },
                ],
            },
            {
                "name": "Test and ship",
                "days": 8,
                "lists": [
                    {
                        "name": "Testing",
                        "tasks": [
                            T("Run the regression tests", 0, 3, 10),
                            T("Fix the bugs found in testing", 2, 4, 14, type="bug", priority=2),
                        ],
                    },
                    {
                        "name": "Release",
                        "tasks": [
                            T("Write the release notes", 4, 2, 3),
                            T(
                                "Deploy to production",
                                6,
                                1,
                                2,
                                priority=1,
                                after=["Fix the bugs found in testing"],
                            ),
                            T(
                                "Check the release with users",
                                7,
                                1,
                                2,
                                after=["Deploy to production"],
                            ),
                        ],
                    },
                ],
            },
        ],
    },
    "event": {
        "name": "Event",
        "summary": "Organise an event: venue, guests, the day itself and the wrap-up.",
        "phases": [
            {
                "name": "Prepare",
                "days": 12,
                "lists": [
                    {
                        "name": "Venue and vendors",
                        "tasks": [
                            T("Shortlist three venues", 0, 3, 4),
                            T(
                                "Book the venue",
                                3,
                                2,
                                2,
                                priority=2,
                                after=["Shortlist three venues"],
                            ),
                            T("Book catering and sound", 5, 4, 5, after=["Book the venue"]),
                        ],
                    },
                    {
                        "name": "Guests",
                        "tasks": [
                            T("Prepare the guest list", 1, 3, 3),
                            T("Send the invitations", 5, 2, 3, after=["Prepare the guest list"]),
                            T("Track replies", 7, 5, 2),
                        ],
                    },
                ],
            },
            {
                "name": "Event day",
                "days": 2,
                "lists": [
                    {
                        "name": "On the day",
                        "tasks": [
                            T("Set up the hall", 0, 1, 6, priority=1),
                            T("Run the programme", 1, 1, 8, priority=1, after=["Set up the hall"]),
                        ],
                    },
                ],
            },
            {
                "name": "Wrap up",
                "days": 5,
                "lists": [
                    {
                        "name": "After the event",
                        "tasks": [
                            T("Pay the vendors", 0, 3, 2),
                            T("Send thank-you notes", 0, 2, 2),
                            T("Share photos and a short report", 2, 3, 4),
                        ],
                    },
                ],
            },
        ],
    },
    "onboarding": {
        "name": "New employee onboarding",
        "summary": "Everything a new colleague needs in the first month.",
        "phases": [
            {
                "name": "Before day one",
                "days": 5,
                "lists": [
                    {
                        "name": "Paperwork and equipment",
                        "tasks": [
                            T("Send the offer letter and contract", 0, 1, 1, priority=2),
                            T("Order the laptop", 0, 3, 1),
                            T(
                                "Create email and Planwise accounts",
                                3,
                                1,
                                1,
                                after=["Order the laptop"],
                            ),
                        ],
                    },
                ],
            },
            {
                "name": "First week",
                "days": 5,
                "lists": [
                    {
                        "name": "Welcome",
                        "tasks": [
                            T("Office tour and introductions", 0, 1, 2),
                            T("Set up the laptop", 0, 1, 3),
                            T("Walk through the team's projects", 1, 2, 4),
                            T("Assign a first small task", 3, 2, 2),
                        ],
                    },
                ],
            },
            {
                "name": "First month",
                "days": 20,
                "lists": [
                    {
                        "name": "Settling in",
                        "tasks": [
                            T("Weekly check-in with the lead", 0, 20, 4),
                            T("Finish the required training", 2, 10, 8),
                            T("One-month review", 18, 2, 2, after=["Finish the required training"]),
                        ],
                    },
                ],
            },
        ],
    },
}


def template_length(spec: dict[str, Any]) -> int:
    return sum(phase["days"] for phase in spec["phases"])


def gallery() -> list[dict[str, Any]]:
    return [
        {
            "key": key,
            "name": spec["name"],
            "summary": spec["summary"],
            "days": template_length(spec),
            "phases": [
                {
                    "name": phase["name"],
                    "days": phase["days"],
                    "task_lists": [task_list["name"] for task_list in phase["lists"]],
                    "task_count": sum(
                        1 + len(task.get("subtasks", ()))
                        for task_list in phase["lists"]
                        for task in task_list["tasks"]
                    ),
                }
                for phase in spec["phases"]
            ],
        }
        for key, spec in TEMPLATES.items()
    ]


def build_project(
    db: Session,
    project: Project,
    actor_id: uuid.UUID,
    spec: dict[str, Any],
    start: date,
    people: list[uuid.UUID] | None = None,
) -> dict[str, Issue]:
    """Create the spec's phases, lists, tasks, sub-tasks and links in `project`.

    Phases follow one another from `start`. `people` (project members) are given the tasks
    in turn; without it tasks start unassigned. Returns the tasks by title.
    """
    locked = lock_project(db, project.id)
    length = template_length(spec)
    if locked.start_date is None:
        locked.start_date = start
    last_day = start + timedelta(days=length - 1)
    if locked.end_date is None or locked.end_date < last_day:
        locked.end_date = last_day
    by_title: dict[str, Issue] = {}
    links: list[tuple[str, str]] = []
    turn = 0
    cursor = start
    for number, phase_spec in enumerate(spec["phases"]):
        phase_end = cursor + timedelta(days=phase_spec["days"] - 1)
        phase = insert_phase(
            db,
            project.id,
            phase_spec["name"],
            owner_id=(
                phase_spec.get("owner_id") or (people[number % len(people)] if people else None)
            ),
            start_date=cursor,
            end_date=phase_end,
        )
        for list_spec in phase_spec["lists"]:
            task_list = insert_task_list(db, project.id, list_spec["name"], phase.id)
            for task in list_spec["tasks"]:
                task_start = cursor + timedelta(days=task.get("start", 0))
                task_due = min(task_start + timedelta(days=task.get("days", 1) - 1), last_day)
                assignee = task.get("assignee_id")
                if assignee is None and people:
                    assignee = people[turn % len(people)]
                    turn += 1
                subtasks = task.get("subtasks", ())
                issue = insert_issue(
                    db,
                    locked,
                    actor_id,
                    {
                        "title": task["title"],
                        "type": task.get("type", "task"),
                        "priority": task.get("priority", 3),
                        "description_md": task.get("description", ""),
                        "assignee_id": assignee,
                        "task_list_id": task_list.id,
                        "start_date": task_start,
                        "due_date": task_due,
                        # With sub-tasks, the estimate is split between them.
                        "estimate_hours": None if subtasks else task.get("estimate"),
                        "label_ids": task.get("label_ids", []),
                        "recurrence": task.get("recurrence"),
                    },
                )
                by_title[task["title"]] = issue
                # Whole half hours each; the last sub-task takes what is left, so they add up.
                share = (
                    round(task["estimate"] / len(subtasks) * 2) / 2
                    if subtasks and task.get("estimate")
                    else None
                )
                for position, sub_title in enumerate(subtasks, start=1):
                    last = share is not None and position == len(subtasks)
                    hours = task["estimate"] - share * (len(subtasks) - 1) if last else share
                    by_title[sub_title] = insert_issue(
                        db,
                        locked,
                        actor_id,
                        {
                            "title": sub_title,
                            "priority": task.get("priority", 3),
                            "assignee_id": assignee,
                            "parent_task_id": issue.id,
                            "start_date": task_start,
                            "due_date": task_due,
                            "estimate_hours": hours,
                        },
                    )
                links.extend((before, task["title"]) for before in task.get("after", ()))
        cursor = phase_end + timedelta(days=1)
    for before, after in links:
        db.add(
            IssueDependency(
                project_id=project.id,
                predecessor_id=by_title[before].id,
                successor_id=by_title[after].id,
            )
        )
    db.flush()
    return by_title
