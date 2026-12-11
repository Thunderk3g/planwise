"""The demo's support operations (docs/support-operations.md), part of `seed-demo`.

Clients for the requesters, the implementation projects and the tickets; SLA levels and an
escalation contact on the Operations desk; two tickets from a second client; and time logged
on tickets. Clients are matched by name; the rest is skipped once the desk has SLA levels.
"""

from __future__ import annotations

from datetime import date, timedelta
from decimal import Decimal

from sqlalchemy import func, select
from sqlalchemy.orm import Session

from app.config import Settings
from app.demo_desk import DESK_KEY, REQUEST_TYPES, agent_comment, requester
from app.models import (
    Client,
    EscalationContact,
    Issue,
    Project,
    RequestType,
    Status,
    SupportLevel,
    Ticket,
    TimeLog,
    User,
)
from app.services.common import audit, utcnow
from app.services.issues import apply_status, event
from app.services.ticket_levels import due_times
from app.services.tickets import raise_ticket
from app.services.workflow import lock_project

SECOND_REQUESTER_EMAIL = "hari@example.com"
# The clients, and the projects that are implementation work for them.
CLIENTS = (
    ("Everest Insurance", ("APP",)),
    ("Himalayan Bank", ("WEB",)),
    ("Lumbini Traders", ()),
)
# SLA targets per level on the Operations desk: (level, first response, resolution) in hours.
LEVELS = (("L1", 4, 24), ("L2", 8, 48), ("L3", 24, 120))
# Hours spent on the tickets (support work): title, person, days ago, hours, note.
TIME_ON_TICKETS = (
    ("Email on my phone stopped syncing", "chandra@example.com", 0, "0.5",
     "Checked the mail server log"),
    ("Order a headset for calls", "asha@example.com", 2, "1",
     "Compared three headsets and ordered one"),
    ("Cannot open the shared drive from the branch office", "chandra@example.com", 3, "2.5",
     "Traced the permission change"),
    ("Cannot open the shared drive from the branch office", "chandra@example.com", 2, "1",
     "Reset branch permissions"),
    ("VPN disconnects every hour", "chandra@example.com", 2, "1.5", "Read the firewall log"),
    ("VPN disconnects every hour", "asha@example.com", 1, "2", "Call with the internet provider"),
)  # fmt: skip


def _clients(session: Session, admin: User) -> tuple[dict[str, Client], int]:
    created = 0
    found: dict[str, Client] = {}
    for name, project_keys in CLIENTS:
        client = session.scalar(select(Client).where(func.lower(Client.name) == name.lower()))
        if client is None:
            client = Client(name=name, is_active=True)
            session.add(client)
            session.flush()
            audit(
                session,
                admin.id,
                "client.created",
                target_type="client",
                target_id=client.id,
                details={"name": name},
            )
            created += 1
        found[name] = client
        for key in project_keys:
            implementation = session.scalar(select(Project).where(Project.key == key))
            if implementation is not None and implementation.client_id is None:
                implementation.client_id = client.id
    return found, created


def seed_support(
    session: Session, settings: Settings, users: dict[str, User], password: str, today: date
) -> int:
    """Returns the new items."""
    admin = users["demo-admin@example.com"]
    clients, created = _clients(session, admin)
    gita = requester(session, password)
    gita.client_id = gita.client_id or clients["Everest Insurance"].id
    hari = requester(session, password, SECOND_REQUESTER_EMAIL, "Hari Bhandari")
    hari.client_id = hari.client_id or clients["Himalayan Bank"].id
    session.flush()

    desk = session.scalar(
        select(Project).where(Project.key == DESK_KEY, Project.service_desk_enabled.is_(True))
    )
    if desk is None or session.scalar(
        select(SupportLevel.level).where(SupportLevel.project_id == desk.id).limit(1)
    ):
        return created
    chandra = users["chandra@example.com"]
    project = lock_project(session, desk.id)
    for level, first_response, resolution in LEVELS:
        session.add(
            SupportLevel(
                project_id=project.id,
                level=level,
                first_response_hours=first_response,
                resolution_hours=resolution,
            )
        )
    session.add(EscalationContact(project_id=project.id, user_id=admin.id))
    audit(
        session,
        admin.id,
        "project.service_desk_updated",
        target_type="project",
        target_id=project.id,
        details={"levels": [level for level, _, _ in LEVELS], "escalation_user_ids": 1},
    )
    types = {
        t.name: t
        for t in session.scalars(select(RequestType).where(RequestType.project_id == project.id))
    }
    for spec in REQUEST_TYPES:
        if spec[0] in types:
            types[spec[0]].default_level = spec[7]
    session.flush()

    # Tickets raised before the levels existed take their client and level now. A target that
    # is already met keeps its due time, as when an agent changes the level.
    requester_clients = {
        user_id: client_id
        for user_id, client_id in session.execute(
            select(User.id, User.client_id).where(User.account_type == "requester")
        )
    }
    by_id = {t.id: t for t in types.values()}
    existing = session.execute(
        select(Ticket, Issue)
        .join(Issue, Issue.id == Ticket.issue_id)
        .where(Ticket.project_id == project.id)
    ).all()
    for ticket, issue in existing:
        request_type = by_id.get(ticket.request_type_id) if ticket.request_type_id else None
        ticket.client_id = (
            ticket.client_id or requester_clients.get(ticket.requester_id) or project.client_id
        )
        ticket.level = request_type.default_level if request_type else "L1"
        first_response_due, resolution_due = due_times(
            session, project.id, request_type, ticket.level, ticket.created_at
        )
        if ticket.first_responded_at is None:
            ticket.first_response_due_at = first_response_due
        if issue.resolved_at is None:
            ticket.resolution_due_at = resolution_due
    session.flush()

    statuses = session.scalars(
        select(Status).where(Status.project_id == project.id).order_by(Status.position)
    ).all()
    in_progress = next(s for s in statuses if s.category == "in_progress")
    done = next(s for s in statuses if s.category == "done")
    now = utcnow()

    # 5. From the bank: answered late (a missed first response), then resolved in time.
    drive_ticket, drive = raise_ticket(
        session, settings, project, types["IT problem"], hari,
        "Cannot open the shared drive from the branch office",
        "Since the network change on Sunday the shared drive asks for a password and then fails.",
        now - timedelta(days=3),
    )  # fmt: skip
    agent_comment(
        session, settings, project, drive, drive_ticket, chandra,
        "Sorry for the wait, Hari. We have reset the drive permissions for the branch. Please "
        "try again.",
        drive_ticket.created_at + timedelta(hours=6),
        internal=False,
    )  # fmt: skip
    apply_status(session, settings, project, drive, done, chandra.id, chandra.display_name)
    drive.resolved_at = drive_ticket.created_at + timedelta(hours=20)

    # 6. From the bank: escalated to L2 and past its resolution target.
    vpn_ticket, vpn = raise_ticket(
        session, settings, project, types["IT problem"], hari,
        "VPN disconnects every hour",
        "The VPN drops every hour on the dot and I lose my session in the core banking screen.",
        now - timedelta(days=3) + timedelta(hours=2),
    )  # fmt: skip
    apply_status(session, settings, project, vpn, in_progress, chandra.id, chandra.display_name)
    agent_comment(
        session, settings, project, vpn, vpn_ticket, chandra,
        "We can see the drops in the firewall log. We are checking it with the internet "
        "provider.",
        vpn_ticket.created_at + timedelta(hours=2),
        internal=False,
    )  # fmt: skip
    vpn_ticket.level = "L2"
    vpn_ticket.resolution_due_at = due_times(
        session, project.id, types["IT problem"], "L2", vpn_ticket.created_at
    )[1]
    event(session, vpn, chandra.id, "field_changed", "level", "L1", "L2")
    created += 2

    # Hours spent on the tickets (support work).
    issues = {
        issue.title: issue
        for issue in session.scalars(select(Issue).where(Issue.project_id == project.id))
    }
    for title, email, days_ago, hours, note in TIME_ON_TICKETS:
        issue = issues.get(title)
        if issue is None:
            continue
        session.add(
            TimeLog(
                project_id=project.id,
                issue_id=issue.id,
                user_id=users[email].id,
                log_date=today - timedelta(days=days_ago),
                hours=Decimal(hours),
                note=note,
            )
        )
        created += 1
    session.flush()
    return created
