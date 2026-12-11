"""Demo data for development and pilots: `python -m app.cli seed-demo` (refused in production).

Creates a few people, two team projects plus the feedback project, labels, a sprint and a
spread of items in English, Nepali and Nepali written in Latin letters, then the planning
demo (app/demo_plan.py): groups, teams, a flagship project with phases, task lists, time
logs and the rest, and two projects built from the template gallery. Operations also gets
a service desk with request types and a few tickets from a portal-only requester
(app/demo_desk.py), then clients, SLA levels, an escalation contact and time logged on
tickets (app/demo_support.py). Safe to run twice: existing people and projects are kept.
"""

from __future__ import annotations

from datetime import timedelta

from sqlalchemy import select

from app.config import Settings
from app.core.rank import key_between
from app.core.security import hash_password
from app.db import Database
from app.models import (
    Comment,
    Issue,
    IssueEvent,
    IssueLabel,
    Label,
    NotificationPref,
    Project,
    ProjectMember,
    Sprint,
    Status,
    User,
)
from app.services.common import find_user_by_email, utcnow
from app.services.projects import create_project

PEOPLE = (
    ("demo-admin@example.com", "Sita Admin", True),
    ("asha@example.com", "Asha Gurung", False),
    ("bikash@example.com", "Bikash Shrestha", False),
    ("chandra@example.com", "Chandra Rai", False),
    ("deepa@example.com", "Deepa Thapa", False),
    ("esha@example.com", "Esha Karki", False),
    ("firoz@example.com", "Firoz Ansari", False),
)

PROJECTS = {
    "MKT": (
        "Marketing",
        "Campaigns, social media and events.",
        {
            "asha@example.com": "admin",
            "bikash@example.com": "member",
            "deepa@example.com": "viewer",
        },
    ),
    "OPS": (
        "Operations",
        "Office, purchasing and IT requests.",
        {"chandra@example.com": "admin", "asha@example.com": "member"},
    ),
}

LABELS = {
    "MKT": (("Social", "blue"), ("Event", "purple"), ("Print", "orange")),
    "OPS": (("IT", "teal"), ("Purchase", "green")),
}

ISSUES = {
    "MKT": (
        ("Dashain campaign plan", "epic", "In Progress", "asha@example.com", 2, 10, ("Social",)),
        ("दशैं शुभकामना पोस्ट तयार गर्नुहोस्", "task", "To Do", "bikash@example.com", 2, 3, ("Social",)),
        (
            "Print flyers for the Pokhara event",
            "task",
            "In Progress",
            "bikash@example.com",
            3,
            6,
            ("Print", "Event"),
        ),
        ("Karyakram ko budget banaune", "task", "To Do", "asha@example.com", 2, -1, ("Event",)),
        ("Website banner shows the old logo", "bug", "To Do", None, 1, 1, ()),
        ("Customer story video", "story", "Done", "asha@example.com", 3, -5, ("Social",)),
        ("Book the hall for the launch", "task", "Done", "bikash@example.com", 4, -10, ("Event",)),
    ),
    "OPS": (
        ("Order new printer toner", "task", "To Do", "chandra@example.com", 3, 2, ("Purchase",)),
        (
            "Wi-Fi drops in the meeting room",
            "bug",
            "In Progress",
            "chandra@example.com",
            1,
            0,
            ("IT",),
        ),
        ("नयाँ कर्मचारीको ल्यापटप सेटअप", "task", "To Do", "asha@example.com", 2, 4, ("IT",)),
    ),
}


def seed_demo(settings: Settings, db: Database, password: str) -> str:
    today = utcnow().astimezone(settings.tz).date()
    with db.session() as session, session.begin():
        users: dict[str, User] = {}
        for email, name, admin in PEOPLE:
            user = find_user_by_email(session, email)
            if user is None:
                user = User(
                    email=email,
                    display_name=name,
                    password_hash=hash_password(password),
                    is_admin=admin,
                )
                session.add(user)
                session.flush()
                session.add(NotificationPref(user_id=user.id))
            users[email] = user
        admin_user = users["demo-admin@example.com"]
        if session.scalar(select(Project.id).where(Project.key == "FEED")) is None:
            create_project(
                session,
                admin_user.id,
                "FEED",
                "Planwise feedback",
                "Team leads file their use cases here before rollout.",
            )
        created = 0
        for key, (name, description, members) in PROJECTS.items():
            if session.scalar(select(Project.id).where(Project.key == key)) is not None:
                continue
            project = create_project(session, admin_user.id, key, name, description)
            project.sprints_enabled = key == "MKT"
            for email, role in members.items():
                session.add(
                    ProjectMember(project_id=project.id, user_id=users[email].id, role=role)
                )
            labels = {}
            for label_name, color in LABELS[key]:
                label = Label(project_id=project.id, name=label_name, color=color)
                session.add(label)
                labels[label_name] = label
            session.flush()
            statuses = {
                s.name: s
                for s in session.scalars(select(Status).where(Status.project_id == project.id))
            }
            sprint = None
            if key == "MKT":
                sprint = Sprint(
                    project_id=project.id,
                    name="Sprint 1",
                    goal="Ready for Dashain",
                    state="active",
                    start_date=today - timedelta(days=3),
                    end_date=today + timedelta(days=11),
                    started_at=utcnow(),
                )
                session.add(sprint)
                session.flush()
            rank = session.scalar(
                select(Issue.rank)
                .order_by(Issue.rank.desc())
                .where(Issue.project_id == project.id)
                .limit(1)
            )
            epic_id = None
            for title, kind, status_name, assignee, priority, due_in, label_names in ISSUES[key]:
                rank = key_between(rank, None)
                status = statuses[status_name]
                issue = Issue(
                    project_id=project.id,
                    number=project.next_issue_number,
                    type=kind,
                    title=title,
                    description_md="",
                    search_body="",
                    status_id=status.id,
                    priority=priority,
                    assignee_id=users[assignee].id if assignee else None,
                    reporter_id=admin_user.id,
                    due_date=today + timedelta(days=due_in),
                    rank=rank,
                    parent_id=epic_id if kind != "epic" and key == "MKT" else None,
                    sprint_id=sprint.id
                    if sprint and kind != "epic" and status_name != "Done"
                    else None,
                    resolved_at=utcnow() if status.category == "done" else None,
                )
                project.next_issue_number += 1
                session.add(issue)
                session.flush()
                if kind == "epic":
                    epic_id = issue.id
                session.add(
                    IssueEvent(
                        project_id=project.id,
                        issue_id=issue.id,
                        actor_id=admin_user.id,
                        kind="created",
                        new_value={"title": title},
                    )
                )
                for label_name in label_names:
                    session.add(
                        IssueLabel(
                            project_id=project.id, issue_id=issue.id, label_id=labels[label_name].id
                        )
                    )
                created += 1
            first = session.scalar(
                select(Issue).where(Issue.project_id == project.id, Issue.number == 2)
            )
            if first is not None:
                session.add(
                    Comment(
                        issue_id=first.id,
                        author_id=users["asha@example.com"].id,
                        body_md=f"@[Bikash](user:{users['bikash@example.com'].id}) "
                        "please use the new brand colours.",
                    )
                )
        from app.demo_plan import seed_plan

        created += seed_plan(session, settings, users, today)
        from app.demo_desk import seed_desk

        created += seed_desk(session, settings, users, password)
        from app.demo_support import seed_support

        created += seed_support(session, settings, users, password, today)
    return (
        f"Demo data ready ({created} new items). "
        "Sign in as demo-admin@example.com with the password you chose, "
        "or as demo-requester@example.com to see the portal."
    )
