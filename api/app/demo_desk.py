"""The demo service desk (docs/ticketing.md), part of `python -m app.cli seed-demo`.

Operations becomes a service desk with three request types, a portal-only requester (not a
member) and four tickets in different states. Skipped when the desk is already set up.
Support operations (clients, SLA levels, escalation, time on tickets) follow in
app/demo_support.py.
"""

from __future__ import annotations

from datetime import datetime, timedelta

from sqlalchemy import select
from sqlalchemy.orm import Session

from app.config import Settings
from app.core.security import hash_password
from app.models import Comment, Issue, NotificationPref, Project, RequestType, Status, Ticket, User
from app.services.common import audit, find_user_by_email, utcnow
from app.services.issues import apply_status, event, issue_key
from app.services.notify import notify
from app.services.projects import touch
from app.services.tickets import excerpt, raise_ticket
from app.services.workflow import lock_project

REQUESTER_EMAIL = "demo-requester@example.com"
DESK_KEY = "OPS"
PORTAL_INTRO = (
    "Ask the Operations team for help with **IT problems**, **purchases** and **new starters**."
    "\n\nWe answer IT problems within 4 hours on working days. For anything urgent, call "
    "extension 200."
)
# name, description, form hint, priority, first response hours, resolution hours, assignee,
# support level
REQUEST_TYPES = (
    (
        "IT problem",
        "Laptop, printer, Wi-Fi or email not working.",
        "Tell us which device it is and what you see on the screen.",
        2, 4, 24, "chandra@example.com", "L1",
    ),
    (
        "Purchase request",
        "Office supplies, equipment and software.",
        "Add a link to the item and say who approved the cost.",
        3, 8, 72, None, "L1",
    ),
    (
        "New starter setup",
        "A laptop, email and access for someone joining.",
        "Give the person's name, start date and team.",
        3, 24, 120, "asha@example.com", "L2",
    ),
)  # fmt: skip


def requester(
    session: Session, password: str, email: str = REQUESTER_EMAIL, name: str = "Gita Poudel"
) -> User:
    """The portal-only requester account with this email, created when it is missing."""
    user = find_user_by_email(session, email)
    if user is None:
        user = User(
            email=email,
            display_name=name,
            password_hash=hash_password(password),
            account_type="requester",
        )
        session.add(user)
        session.flush()
        session.add(NotificationPref(user_id=user.id))
    return user


def agent_comment(
    session: Session,
    settings: Settings,
    project: Project,
    issue: Issue,
    ticket: Ticket,
    agent: User,
    body: str,
    at: datetime,
    *,
    internal: bool,
) -> None:
    """An agent's comment. A public reply meets the first-response target, waits on the
    requester and notifies them (tickets.on_comment_added); an internal note changes nothing."""
    comment = Comment(
        issue_id=issue.id,
        author_id=agent.id,
        body_md=body,
        is_internal=internal,
        created_at=at,
        updated_at=at,
    )
    session.add(comment)
    session.flush()
    event(session, issue, agent.id, "comment_added", new={"comment_id": str(comment.id)})
    if internal:
        return
    if ticket.first_responded_at is None:
        ticket.first_responded_at = at
    ticket.waiting_on = "requester"
    ticket.last_public_activity_at = at
    ticket.updated_at = at
    notify(
        session,
        settings,
        kind="ticket_reply",
        recipients=[ticket.requester_id],
        actor_id=agent.id,
        project_id=project.id,
        issue_id=issue.id,
        payload={
            "issue_key": issue_key(project, issue),
            "title": issue.title,
            "issue_title": issue.title,
            "author_name": agent.display_name,
            "actor_name": agent.display_name,
            "excerpt": excerpt(body),
        },
        ticket_issue_id=issue.id,
    )


def seed_desk(session: Session, settings: Settings, users: dict[str, User], password: str) -> int:
    """Returns the tickets created."""
    gita = requester(session, password)
    found = session.scalar(select(Project).where(Project.key == DESK_KEY))
    if (
        found is None
        or found.service_desk_enabled
        or session.scalar(select(RequestType.id).where(RequestType.project_id == found.id))
    ):
        return 0
    admin = users["demo-admin@example.com"]
    chandra = users["chandra@example.com"]
    asha = users["asha@example.com"]
    project = lock_project(session, found.id)
    project.service_desk_enabled = True
    project.portal_intro = PORTAL_INTRO
    touch(project)
    audit(
        session,
        admin.id,
        "project.service_desk_updated",
        target_type="project",
        target_id=project.id,
        details={"enabled": True, "portal_intro": True},
    )
    types: dict[str, RequestType] = {}
    for position, spec in enumerate(REQUEST_TYPES):
        name, description, hint, priority, first, resolution, assignee, level = spec
        request_type = RequestType(
            project_id=project.id,
            name=name,
            description=description,
            form_hint=hint,
            default_priority=priority,
            first_response_hours=first,
            resolution_hours=resolution,
            default_assignee_id=users[assignee].id if assignee else None,
            default_level=level,
            position=position,
        )
        session.add(request_type)
        session.flush()
        audit(
            session,
            admin.id,
            "request_type.created",
            target_type="request_type",
            target_id=request_type.id,
            details={"name": name},
        )
        types[name] = request_type

    statuses = session.scalars(
        select(Status).where(Status.project_id == project.id).order_by(Status.position)
    ).all()
    in_progress = next(s for s in statuses if s.category == "in_progress")
    done = next(s for s in statuses if s.category == "done")
    now = utcnow()

    # 1. New: raised a little while ago, nobody has answered yet.
    raise_ticket(
        session, settings, project, types["IT problem"], gita,
        "Printer on the second floor jams every morning",
        "The big printer near the stairs jams on the first job of the day. After clearing it "
        "twice it works.",
        now - timedelta(minutes=90),
    )  # fmt: skip

    # 2. Under way: a public reply from the agent and an internal note the requester never sees.
    mail_ticket, mail = raise_ticket(
        session, settings, project, types["IT problem"], gita,
        "Email on my phone stopped syncing",
        "Since yesterday my work email does not update on my phone. The laptop is fine.",
        now - timedelta(hours=5),
    )  # fmt: skip
    apply_status(session, settings, project, mail, in_progress, chandra.id, chandra.display_name)
    agent_comment(
        session, settings, project, mail, mail_ticket, chandra,
        "Thanks Gita. Please remove the account from the phone and add it again, then tell us "
        "if it syncs.",
        now - timedelta(hours=4),
        internal=False,
    )  # fmt: skip
    agent_comment(
        session, settings, project, mail, mail_ticket, chandra,
        "Third phone this week after the mail server update. If re-adding fails, reset the "
        "device token.",
        now - timedelta(hours=3.5),
        internal=True,
    )  # fmt: skip

    # 3. Resolved in time and rated by the requester.
    headset_ticket, headset = raise_ticket(
        session, settings, project, types["Purchase request"], gita,
        "Order a headset for calls",
        "I take customer calls all day and need a headset with a microphone. My manager "
        "approved it.",
        now - timedelta(days=2),
    )  # fmt: skip
    agent_comment(
        session, settings, project, headset, headset_ticket, asha,
        "Ordered today. It should arrive on Thursday and we will bring it to your desk.",
        headset_ticket.created_at + timedelta(hours=3),
        internal=False,
    )  # fmt: skip
    apply_status(session, settings, project, headset, done, asha.id, asha.display_name)
    headset.resolved_at = headset_ticket.created_at + timedelta(hours=30)
    headset_ticket.satisfaction = 5
    headset_ticket.satisfaction_comment = "Quick and friendly, thank you!"
    headset_ticket.rated_at = now - timedelta(hours=12)
    headset_ticket.updated_at = now - timedelta(hours=12)
    event(session, headset, gita.id, "field_changed", "satisfaction", None, 5)

    # 4. Still waiting: the first-response target has passed.
    raise_ticket(
        session, settings, project, types["New starter setup"], gita,
        "Laptop and email for Sunita, who starts on Sunday",
        "Sunita Lama joins the call centre team on Sunday. She needs a laptop, an email account "
        "and the shared drive.",
        now - timedelta(hours=30),
    )  # fmt: skip
    session.flush()
    return 4
