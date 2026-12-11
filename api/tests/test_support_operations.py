"""Support operations (docs/support-operations.md): clients, levels, escalation and the support
reports."""

from __future__ import annotations

import uuid
from collections.abc import Callable
from dataclasses import dataclass
from datetime import UTC, date, datetime, timedelta
from typing import Any

from fastapi import FastAPI
from sqlalchemy import select
from sqlalchemy.orm import Session

from app.config import Settings
from app.db import Database
from app.models import (
    AuditEvent,
    Client,
    Issue,
    IssueEvent,
    Notification,
    Project,
    ProjectMember,
    Ticket,
    User,
)
from app.services.support import local_date
from app.services.tickets import sla_breach_alerts
from tests.helpers import (
    PASSWORD,
    Api,
    Response,
    make_project,
    make_user,
    random_id,
    signed_in,
    statuses,
)


@dataclass
class Desk:
    admin: User
    agent: User
    requester: User
    boss: User
    project: Project
    type_id: str
    admin_api: Api
    agent_api: Api
    requester_api: Api
    boss_api: Api


def first_field(response: Response) -> str:
    return response.json()["error"]["details"]["fields"][0]["field"]


def iso(day: date) -> str:
    return day.isoformat()


def today(settings: Settings) -> date:
    return datetime.now(UTC).astimezone(settings.tz).date()


def make_client(db: Session, name: str, *, active: bool = True) -> Client:
    client = Client(name=name, is_active=active)
    db.add(client)
    db.commit()
    return client


def set_client(db: Session, user: User, client: Client | None) -> None:
    row = db.get(User, user.id)
    assert row is not None
    row.client_id = client.id if client else None
    db.commit()


def set_project_client(db: Session, project: Project, client: Client | None) -> None:
    row = db.get(Project, project.id)
    assert row is not None
    row.client_id = client.id if client else None
    db.commit()


def set_up(
    app: FastAPI,
    db: Session,
    first_response_hours: int | None = 4,
    resolution_hours: int | None = 24,
) -> Desk:
    admin = make_user(db, "lead@example.com", "Desk Lead")
    agent = make_user(db, "agent@example.com", "Agent Smith")
    requester = make_user(db, "asker@example.com", "Asha Asker", account_type="requester")
    boss = make_user(db, "boss@example.com", "Big Boss", is_admin=True)
    project = make_project(db, "IT", {admin: "admin", agent: "member"}, name="IT help")
    admin_api = signed_in(app, admin)
    assert admin_api.patch("/projects/IT/service-desk", json={"enabled": True}).status_code == 200
    response = admin_api.post(
        "/projects/IT/request-types",
        json={
            "name": "Laptop problem",
            "first_response_hours": first_response_hours,
            "resolution_hours": resolution_hours,
        },
    )
    assert response.status_code == 201, response.text
    return Desk(
        admin,
        agent,
        requester,
        boss,
        project,
        response.json()["id"],
        admin_api,
        signed_in(app, agent),
        signed_in(app, requester),
        signed_in(app, boss),
    )


def raise_ticket(api: Api, type_id: str, title: str = "Screen flickers", key: str = "IT") -> Any:
    response = api.post(
        f"/portal/desks/{key}/tickets", json={"request_type_id": type_id, "title": title}
    )
    assert response.status_code == 201, response.text
    return response.json()


def ticket_row(database: Database, key: str) -> tuple[Ticket, Issue]:
    prefix, number = key.split("-")
    with database.session() as session:
        issue = session.scalars(
            select(Issue)
            .join(Project, Project.id == Issue.project_id)
            .where(Project.key == prefix, Issue.number == int(number))
        ).one()
        ticket = session.get(Ticket, issue.id)
        assert ticket is not None
        return ticket, issue


def edit(database: Database, key: str, change: Callable[[Ticket, Issue], None]) -> None:
    """Change a ticket (and its issue) directly, for times the API sets itself."""
    prefix, number = key.split("-")
    with database.session() as session, session.begin():
        issue = session.scalars(
            select(Issue)
            .join(Project, Project.id == Issue.project_id)
            .where(Project.key == prefix, Issue.number == int(number))
        ).one()
        ticket = session.get(Ticket, issue.id)
        assert ticket is not None
        change(ticket, issue)


def ok(response: Response, status: int = 200) -> Any:
    assert response.status_code == status, response.text
    return response.json()


# --- 1. clients ---------------------------------------------------------------------------
def test_admins_manage_clients(app: FastAPI, db: Session) -> None:
    admin = signed_in(app, make_user(db, "admin@example.com", is_admin=True))
    staff = signed_in(app, make_user(db, "staff@example.com"))
    requester = signed_in(app, make_user(db, "asker@example.com", account_type="requester"))

    acme = ok(admin.post("/admin/clients", json={"name": "  Acme Ltd  "}), 201)
    assert acme["name"] == "Acme Ltd"
    assert acme["is_active"] is True
    assert (acme["user_count"], acme["project_count"], acme["open_tickets"]) == (0, 0, 0)
    beta = ok(admin.post("/admin/clients", json={"name": "beta bank"}), 201)

    duplicate = admin.post("/admin/clients", json={"name": "ACME LTD"})
    assert duplicate.status_code == 409
    assert duplicate.json()["error"]["code"] == "conflict"
    blank = admin.post("/admin/clients", json={"name": "   "})
    assert blank.status_code == 422
    assert first_field(blank) == "name"
    assert admin.post("/admin/clients", json={"name": "x" * 121}).status_code == 422
    ok(admin.post("/admin/clients", json={"name": "y" * 120}), 201)

    renamed = ok(admin.patch(f"/admin/clients/{acme['id']}", json={"name": "Acme Group"}))
    assert renamed["name"] == "Acme Group"
    clash = admin.patch(f"/admin/clients/{beta['id']}", json={"name": "acme group"})
    assert clash.status_code == 409
    # Renaming to its own name in another case is not a clash.
    ok(admin.patch(f"/admin/clients/{acme['id']}", json={"name": "ACME Group"}))
    inactive = ok(admin.patch(f"/admin/clients/{beta['id']}", json={"is_active": False}))
    assert inactive["is_active"] is False
    assert admin.patch(f"/admin/clients/{random_id()}", json={"name": "Ghost"}).status_code == 404
    assert admin.patch("/admin/clients/not-a-uuid", json={"name": "Ghost"}).status_code == 422
    assert admin.patch(f"/admin/clients/{beta['id']}", json={"is_active": None}).status_code == 422

    listed = ok(admin.get("/admin/clients"))
    assert [c["name"] for c in listed] == ["ACME Group", "beta bank", "y" * 120]
    # Pickers list active clients only, as {id, name}.
    picker = ok(staff.get("/clients"))
    assert [c["name"] for c in picker] == ["ACME Group", "y" * 120]
    assert sorted(picker[0]) == ["id", "name"]

    assert staff.get("/admin/clients").status_code == 403
    assert staff.post("/admin/clients", json={"name": "Nope"}).status_code == 403
    assert requester.get("/clients").status_code == 403

    audit = db.scalars(select(AuditEvent).where(AuditEvent.action.like("client.%"))).all()
    assert sum(1 for e in audit if e.action == "client.created") == 3
    assert sum(1 for e in audit if e.action == "client.updated") == 3
    assert any(
        e.action == "client.updated"
        and str(e.target_id) == beta["id"]
        and e.details.get("is_active") is False
        for e in audit
    )


def test_client_counts_cover_users_projects_and_open_tickets(
    app: FastAPI, db: Session, database: Database
) -> None:
    desk = set_up(app, db)
    client = make_client(db, "Acme")
    set_client(db, desk.requester, client)
    set_project_client(db, desk.project, client)
    raise_ticket(desk.requester_api, desk.type_id, "One")
    raise_ticket(desk.requester_api, desk.type_id, "Two")
    edit(database, "IT-2", lambda _, issue: setattr(issue, "resolved_at", datetime.now(UTC)))
    [row] = ok(desk.boss_api.get("/admin/clients"))
    assert (row["user_count"], row["project_count"], row["open_tickets"]) == (1, 1, 1)


def test_users_invites_and_me_carry_their_client(app: FastAPI, db: Session) -> None:
    boss = signed_in(app, make_user(db, "boss@example.com", "Big Boss", is_admin=True))
    person = make_user(db, "person@example.com")
    client = make_client(db, "Acme")

    updated = ok(boss.patch(f"/admin/users/{person.id}", json={"client_id": str(client.id)}))
    assert updated["client"]["name"] == "Acme"
    unknown = boss.patch(f"/admin/users/{person.id}", json={"client_id": random_id()})
    assert unknown.status_code == 422
    assert first_field(unknown) == "client_id"

    people = ok(boss.get("/admin/users"))["users"]
    listed = next(u for u in people if u["email"] == "person@example.com")
    assert listed["client"]["id"] == str(client.id)
    assert next(u for u in people if u["email"] == "boss@example.com")["client"] is None

    me = ok(signed_in(app, person).get("/auth/me"))
    assert me["user"]["client"]["name"] == "Acme"
    cleared = ok(boss.patch(f"/admin/users/{person.id}", json={"client_id": None}))
    assert cleared["client"] is None
    assert ok(signed_in(app, person).get("/auth/me"))["user"]["client"] is None

    bad_invite = boss.post(
        "/admin/invites",
        json={"email": "x@example.com", "account_type": "requester", "client_id": random_id()},
    )
    assert bad_invite.status_code == 422
    assert first_field(bad_invite) == "client_id"
    invite = ok(
        boss.post(
            "/admin/invites",
            json={
                "email": "asker@example.com",
                "account_type": "requester",
                "client_id": str(client.id),
            },
        ),
        201,
    )
    assert invite["invite"]["client"]["name"] == "Acme"
    invites = ok(boss.get("/admin/invites"))
    assert [i["client"]["name"] for i in invites] == ["Acme"]
    token = invite["link"].split("token=")[1]
    accepted = ok(
        Api(app).post(
            "/auth/invites/accept",
            json={"token": token, "display_name": "Asha Asker", "password": PASSWORD},
        )
    )
    assert accepted["user"]["client"]["name"] == "Acme"
    db.expire_all()
    asker = db.scalars(select(User).where(User.email == "asker@example.com")).one()
    assert asker.client_id == client.id
    actions = set(db.scalars(select(AuditEvent.action)))
    assert "user.client_changed" in actions


def test_projects_carry_their_client(app: FastAPI, db: Session) -> None:
    lead = make_user(db, "lead@example.com")
    member = make_user(db, "member@example.com")
    make_project(db, "APP", {lead: "admin", member: "member"})
    client = make_client(db, "Acme")
    lead_api = signed_in(app, lead)
    assert ok(lead_api.get("/projects/APP"))["client"] is None
    patched = ok(lead_api.patch("/projects/APP", json={"client_id": str(client.id)}))
    assert patched["client"]["name"] == "Acme"
    [listed] = ok(lead_api.get("/projects"))
    assert listed["client"]["id"] == str(client.id)
    unknown = lead_api.patch("/projects/APP", json={"client_id": random_id()})
    assert unknown.status_code == 422
    assert first_field(unknown) == "client_id"
    member_api = signed_in(app, member)
    assert member_api.patch("/projects/APP", json={"client_id": None}).status_code == 403
    assert ok(lead_api.patch("/projects/APP", json={"client_id": None}))["client"] is None


# --- 2. levels and due times --------------------------------------------------------------
def test_request_types_have_a_default_level(app: FastAPI, db: Session) -> None:
    desk = set_up(app, db)
    settings = ok(desk.admin_api.get("/projects/IT/service-desk"))
    assert settings["request_types"][0]["default_level"] == "L1"
    created = ok(
        desk.admin_api.post(
            "/projects/IT/request-types", json={"name": "Outage", "default_level": "L3"}
        ),
        201,
    )
    assert created["default_level"] == "L3"
    bad = desk.admin_api.post(
        "/projects/IT/request-types", json={"name": "Other", "default_level": "L4"}
    )
    assert bad.status_code == 422
    assert first_field(bad) == "default_level"
    path = f"/projects/IT/request-types/{desk.type_id}"
    updated = ok(desk.admin_api.patch(path, json={"default_level": "L2"}))
    assert updated["default_level"] == "L2"
    assert desk.admin_api.patch(path, json={"default_level": None}).status_code == 422
    [portal] = ok(desk.requester_api.get("/portal/desks"))
    types = {t["name"]: t for t in portal["request_types"]}
    assert types["Laptop problem"]["default_level"] == "L2"
    assert types["Outage"]["default_level"] == "L3"


def test_desk_settings_hold_level_targets_and_escalation_contacts(
    app: FastAPI, db: Session
) -> None:
    desk = set_up(app, db)
    settings = ok(desk.agent_api.get("/projects/IT/service-desk"))
    assert [lvl["level"] for lvl in settings["levels"]] == ["L1", "L2", "L3"]
    assert all(lvl["first_response_hours"] is None for lvl in settings["levels"])
    assert settings["escalation_contacts"] == []

    def patch(body: dict[str, Any]) -> Response:
        return desk.admin_api.patch("/projects/IT/service-desk", json=body)

    levels = ok(
        patch(
            {
                "levels": [
                    {"level": "L2", "first_response_hours": 2, "resolution_hours": 8},
                    {"level": "L1", "resolution_hours": 48},
                ]
            }
        )
    )["levels"]
    assert (levels[1]["first_response_hours"], levels[1]["resolution_hours"]) == (2, 8)
    assert (levels[0]["first_response_hours"], levels[0]["resolution_hours"]) == (None, 48)
    assert levels[2]["resolution_hours"] is None

    # A level given again replaces its row; the others are kept.
    replaced = ok(patch({"levels": [{"level": "L2", "resolution_hours": 10}]}))["levels"]
    assert (replaced[1]["first_response_hours"], replaced[1]["resolution_hours"]) == (None, 10)
    assert replaced[0]["resolution_hours"] == 48
    # A null list changes nothing.
    assert ok(patch({"levels": None}))["levels"] == replaced

    assert first_field(patch({"levels": [{"level": "L9"}]})) == "levels.0.level"
    bad_hours = patch({"levels": [{"level": "L1", "resolution_hours": 0}]})
    assert bad_hours.status_code == 422
    assert first_field(bad_hours) == "levels.0.resolution_hours"
    assert patch({"levels": [{"level": "L1", "resolution_hours": 8761}]}).status_code == 422
    twice = patch({"levels": [{"level": "L1"}, {"level": "L1"}]})
    assert first_field(twice) == "levels.1.level"

    # Escalation contacts: staff of the project, or global admins.
    outsider = make_user(db, "outsider@example.com")
    agent, boss = str(desk.agent.id), str(desk.boss.id)
    contacts = ok(patch({"escalation_user_ids": [agent, boss, agent]}))
    assert [c["display_name"] for c in contacts["escalation_contacts"]] == [
        "Agent Smith",
        "Big Boss",
    ]
    for refused in (str(outsider.id), str(desk.requester.id), random_id()):
        response = patch({"escalation_user_ids": [str(desk.admin.id), refused]})
        assert response.status_code == 422
        assert first_field(response) == "escalation_user_ids"
    only_lead = ok(patch({"escalation_user_ids": [str(desk.admin.id)]}))
    assert [c["display_name"] for c in only_lead["escalation_contacts"]] == ["Desk Lead"]
    assert ok(patch({"escalation_user_ids": []}))["escalation_contacts"] == []
    assert patch({"escalation_user_ids": None}).status_code == 422
    forbidden = desk.agent_api.patch("/projects/IT/service-desk", json={"escalation_user_ids": []})
    assert forbidden.status_code == 403


def test_a_new_ticket_takes_its_client_level_and_level_targets(
    app: FastAPI, db: Session, database: Database
) -> None:
    desk = set_up(app, db, first_response_hours=4, resolution_hours=24)
    mine = make_client(db, "Requester Co")
    desk_client = make_client(db, "Desk Co")

    # No client anywhere: none. Type hours, as there are no level targets.
    raise_ticket(desk.requester_api, desk.type_id, "No client")
    plain, _ = ticket_row(database, "IT-1")
    assert plain.client_id is None
    assert plain.level == "L1"
    assert plain.first_response_due_at == plain.created_at + timedelta(hours=4)
    assert plain.resolution_due_at == plain.created_at + timedelta(hours=24)

    # The desk project's client, and level targets where set (the rest from the type).
    set_project_client(db, desk.project, desk_client)
    ok(
        desk.admin_api.patch(
            f"/projects/IT/request-types/{desk.type_id}", json={"default_level": "L2"}
        )
    )
    ok(
        desk.admin_api.patch(
            "/projects/IT/service-desk", json={"levels": [{"level": "L2", "resolution_hours": 8}]}
        )
    )
    raise_ticket(desk.requester_api, desk.type_id, "Desk client")
    second, _ = ticket_row(database, "IT-2")
    assert second.client_id == desk_client.id
    assert second.level == "L2"
    assert second.first_response_due_at == second.created_at + timedelta(hours=4)
    assert second.resolution_due_at == second.created_at + timedelta(hours=8)

    # The requester's own client wins over the project's.
    set_client(db, desk.requester, mine)
    raise_ticket(desk.requester_api, desk.type_id, "Requester client")
    info = ok(desk.agent_api.get("/issues/IT-3"))["ticket"]
    assert info["client"]["name"] == "Requester Co"
    assert info["level"] == "L2"

    # No hours anywhere: no targets.
    bare = ok(desk.admin_api.post("/projects/IT/request-types", json={"name": "Question"}), 201)
    raise_ticket(desk.requester_api, bare["id"], "No targets")
    none, _ = ticket_row(database, "IT-4")
    assert none.first_response_due_at is None
    assert none.resolution_due_at is None
    # The portal never shows the agent-side fields.
    portal = ok(desk.requester_api.get("/portal/tickets/IT-3"))
    assert "logged_hours" not in portal
    assert "level" not in portal


# --- 3. tickets ---------------------------------------------------------------------------
def test_ticket_output_shows_elapsed_and_logged_hours(
    app: FastAPI, db: Session, database: Database
) -> None:
    desk = set_up(app, db)
    raise_ticket(desk.requester_api, desk.type_id)
    ok(desk.agent_api.post("/issues/IT-1/time-logs", json={"hours": 1.25}), 201)
    ok(desk.admin_api.post("/issues/IT-1/time-logs", json={"hours": 0.5}), 201)
    created = datetime.now(UTC) - timedelta(hours=3, minutes=2)

    def backdate(ticket: Ticket, issue: Issue) -> None:
        ticket.created_at = created
        issue.created_at = created

    edit(database, "IT-1", backdate)
    info = ok(desk.agent_api.get("/issues/IT-1"))["ticket"]
    assert info["logged_hours"] == 1.75
    assert info["elapsed_hours"] == 3.0
    assert info["level"] == "L1"
    assert info["client"] is None

    # Resolved: elapsed stops at resolved_at.
    edit(
        database,
        "IT-1",
        lambda _, issue: setattr(issue, "resolved_at", created + timedelta(hours=1.5)),
    )
    item = ok(desk.agent_api.get("/issues/IT-1"))["ticket"]
    assert item["elapsed_hours"] == 1.5
    assert item["logged_hours"] == 1.75


def test_agents_change_a_tickets_client_and_level(
    app: FastAPI, db: Session, database: Database
) -> None:
    desk = set_up(app, db, first_response_hours=4, resolution_hours=24)
    client = make_client(db, "Acme")
    ok(
        desk.admin_api.patch(
            "/projects/IT/service-desk",
            json={
                "levels": [
                    {"level": "L3", "first_response_hours": 1, "resolution_hours": 6},
                    {"level": "L2", "resolution_hours": 12},
                ]
            },
        )
    )
    raise_ticket(desk.requester_api, desk.type_id)
    before, _ = ticket_row(database, "IT-1")

    def change(body: dict[str, Any], api: Api | None = None) -> Response:
        return (api or desk.agent_api).patch("/issues/IT-1/ticket", json=body)

    with_client = ok(change({"client_id": str(client.id)}))
    assert with_client["client"]["name"] == "Acme"
    assert with_client["level"] == "L1"

    raised = ok(change({"level": "L3"}))
    assert raised["level"] == "L3"
    assert raised["client"]["name"] == "Acme"
    l3, _ = ticket_row(database, "IT-1")
    assert l3.first_response_due_at == before.created_at + timedelta(hours=1)
    assert l3.resolution_due_at == before.created_at + timedelta(hours=6)
    # The same level again changes nothing.
    ok(change({"level": "L3"}))

    # The first response is met: it keeps its due time; resolution falls back per target.
    ok(desk.agent_api.post("/issues/IT-1/comments", json={"body_md": "On it"}), 201)
    ok(change({"level": "L2"}))
    l2, _ = ticket_row(database, "IT-1")
    assert l2.first_responded_at is not None
    assert l2.first_response_due_at == before.created_at + timedelta(hours=1)
    assert l2.resolution_due_at == before.created_at + timedelta(hours=12)

    # A met resolution keeps its due time too; L1 has no targets, so the type's hours apply.
    edit(database, "IT-1", lambda _, issue: setattr(issue, "resolved_at", datetime.now(UTC)))
    ok(change({"level": "L1"}))
    l1, _ = ticket_row(database, "IT-1")
    assert l1.first_response_due_at == before.created_at + timedelta(hours=1)
    assert l1.resolution_due_at == before.created_at + timedelta(hours=12)

    assert ok(change({"client_id": None}))["client"] is None

    bad_client = change({"client_id": random_id()})
    assert bad_client.status_code == 422
    assert first_field(bad_client) == "client_id"
    bad_level = change({"level": "L4"})
    assert bad_level.status_code == 422
    assert first_field(bad_level) == "level"
    assert change({"level": None}).status_code == 422

    # Not a ticket: 404. Viewers can't change it; requesters never reach it.
    ok(desk.agent_api.post("/projects/IT/issues", json={"title": "Plain task"}), 201)
    plain = desk.agent_api.patch("/issues/IT-2/ticket", json={"level": "L2"})
    assert plain.status_code == 404
    viewer = make_user(db, "viewer@example.com")
    db.add(ProjectMember(project_id=desk.project.id, user_id=viewer.id, role="viewer"))
    db.commit()
    assert change({"level": "L2"}, signed_in(app, viewer)).status_code == 403
    assert change({"level": "L2"}, desk.requester_api).status_code == 403

    fields = list(
        db.scalars(select(IssueEvent.field).where(IssueEvent.field.in_(("level", "client"))))
    )
    assert fields.count("level") == 3
    assert fields.count("client") == 2


def test_the_queue_filters_by_client_and_level(app: FastAPI, db: Session) -> None:
    desk = set_up(app, db)
    acme = make_client(db, "Acme")
    for title in ("One", "Two", "Three"):
        raise_ticket(desk.requester_api, desk.type_id, title)
    body = {"client_id": str(acme.id), "level": "L2"}
    ok(desk.agent_api.patch("/issues/IT-1/ticket", json=body))
    ok(desk.agent_api.patch("/issues/IT-2/ticket", json={"client_id": str(acme.id)}))

    def keys(query: str) -> list[str]:
        queue = ok(desk.agent_api.get(f"/projects/IT/queue{query}"))
        return sorted(i["issue"]["key"] for i in queue["items"])

    by_client = ok(desk.agent_api.get(f"/projects/IT/queue?client_id={acme.id}"))
    assert sorted(i["issue"]["key"] for i in by_client["items"]) == ["IT-1", "IT-2"]
    assert by_client["counts"]["open"] == 2
    assert by_client["items"][0]["ticket"]["client"]["name"] == "Acme"
    assert keys("?client_id=none") == ["IT-3"]
    assert keys("?level=L2") == ["IT-1"]
    assert keys(f"?client_id={acme.id}&level=L1") == ["IT-2"]
    assert keys("?level=L3") == []
    bad = desk.agent_api.get("/projects/IT/queue?client_id=acme")
    assert bad.status_code == 422
    assert first_field(bad) == "client_id"
    assert first_field(desk.agent_api.get("/projects/IT/queue?level=L5")) == "level"


# --- 4. escalation ------------------------------------------------------------------------
def test_missed_targets_reach_escalation_contacts_once(
    app: FastAPI, db: Session, database: Database, settings: Settings
) -> None:
    desk = set_up(app, db)
    client = make_client(db, "Acme")
    set_client(db, desk.requester, client)
    raise_ticket(desk.requester_api, desk.type_id)
    # The desk admin is also an escalation contact: still one notification each.
    ids = [str(desk.boss.id), str(desk.admin.id)]
    ok(desk.admin_api.patch("/projects/IT/service-desk", json={"escalation_user_ids": ids}))
    ok(desk.agent_api.patch("/issues/IT-1/ticket", json={"level": "L2"}))

    def overdue(ticket: Ticket, _: Issue) -> None:
        ticket.first_response_due_at = datetime.now(UTC) - timedelta(minutes=5)
        ticket.resolution_due_at = datetime.now(UTC) - timedelta(minutes=1)

    edit(database, "IT-1", overdue)
    with database.session() as session, session.begin():
        assert sla_breach_alerts(session, settings)["notified"] == 4
    with database.session() as session, session.begin():
        assert sla_breach_alerts(session, settings)["notified"] == 0
    db.expire_all()
    notes = db.scalars(select(Notification).where(Notification.kind == "sla_breached")).all()
    assert len(notes) == 4
    assert sum(1 for n in notes if n.user_id == desk.boss.id) == 2
    assert sum(1 for n in notes if n.user_id == desk.admin.id) == 2
    assert all(n.payload["level"] == "L2" for n in notes)
    assert all(n.payload["client_name"] == "Acme" for n in notes)
    texts = [n["text"] for n in ok(desk.boss_api.get("/notifications"))["items"]]
    assert "IT-1 (L2) missed its first response target: Screen flickers" in texts
    assert "IT-1 (L2) missed its resolution target: Screen flickers" in texts


def test_with_an_assignee_the_alert_goes_to_them_and_the_contacts(
    app: FastAPI, db: Session, database: Database, settings: Settings
) -> None:
    desk = set_up(app, db)
    raise_ticket(desk.requester_api, desk.type_id)
    body = {"escalation_user_ids": [str(desk.boss.id)]}
    ok(desk.admin_api.patch("/projects/IT/service-desk", json=body))

    def assign(ticket: Ticket, issue: Issue) -> None:
        issue.assignee_id = desk.agent.id
        ticket.first_response_due_at = datetime.now(UTC) - timedelta(minutes=5)

    edit(database, "IT-1", assign)
    with database.session() as session, session.begin():
        assert sla_breach_alerts(session, settings)["notified"] == 2
    notes = db.scalars(select(Notification).where(Notification.kind == "sla_breached")).all()
    assert sorted(str(n.user_id) for n in notes) == sorted([str(desk.agent.id), str(desk.boss.id)])
    assert all(n.dedupe_key == f"sla:{n.issue_id}:first_response:{n.user_id}" for n in notes)
    assert all(n.payload["client_name"] is None for n in notes)


# --- 5. overview --------------------------------------------------------------------------
def test_the_overview_counts_visible_tickets_by_client_level_status_and_desk(
    app: FastAPI, db: Session, database: Database
) -> None:
    desk = set_up(app, db)
    acme = make_client(db, "Acme")
    beta = make_client(db, "Beta")
    # A second desk the agent is not a member of.
    hr_lead = make_user(db, "hr@example.com", "Hari HR")
    make_project(db, "HR", {hr_lead: "admin"}, name="People help")
    hr_api = signed_in(app, hr_lead)
    ok(hr_api.patch("/projects/HR/service-desk", json={"enabled": True}))
    hr_type = ok(
        hr_api.post(
            "/projects/HR/request-types", json={"name": "Payslip", "first_response_hours": 2}
        ),
        201,
    )

    for n in range(1, 6):
        raise_ticket(desk.requester_api, desk.type_id, f"IT {n}")
    raise_ticket(desk.requester_api, hr_type["id"], "Payslip missing", "HR")
    patches = {
        "IT-1": {"client_id": str(acme.id), "level": "L2"},
        "IT-2": {"client_id": str(acme.id)},
        "IT-3": {"client_id": str(beta.id)},
        "IT-4": {"client_id": str(beta.id)},
    }
    for key, body in patches.items():
        ok(desk.agent_api.patch(f"/issues/{key}/ticket", json=body))
    status = statuses(db, desk.project)
    moves = {"IT-2": "In Progress", "IT-3": "Done", "IT-4": "Done"}
    for key, name in moves.items():
        ok(desk.agent_api.patch(f"/issues/{key}", json={"status_id": str(status[name].id)}))
    # IT-1 is past its first response; IT-3 was resolved late.
    edit(
        database,
        "IT-1",
        lambda ticket, _: setattr(
            ticket, "first_response_due_at", datetime.now(UTC) - timedelta(hours=1)
        ),
    )

    def late(ticket: Ticket, issue: Issue) -> None:
        assert issue.resolved_at is not None
        ticket.resolution_due_at = issue.resolved_at - timedelta(hours=2)

    edit(database, "IT-3", late)
    # IT-5 is soft-deleted: it is left out.
    edit(database, "IT-5", lambda _, issue: setattr(issue, "deleted_at", datetime.now(UTC)))

    overview = ok(desk.agent_api.get("/support/overview"))
    assert overview["totals"] == {"open": 2, "closed": 2, "breached": 2}
    clients = overview["by_client"]
    assert [c["client"]["name"] for c in clients] == ["Acme", "Beta"]
    acme_row = clients[0]
    assert (acme_row["open"], acme_row["closed"], acme_row["breached"]) == (2, 0, 1)
    assert acme_row["by_level"]["L2"] == {"open": 1, "closed": 0, "breached": 1}
    assert acme_row["by_level"]["L1"]["open"] == 1
    assert acme_row["by_level"]["L3"]["open"] == 0
    assert (clients[1]["closed"], clients[1]["breached"]) == (2, 1)
    by_status = {s["name"]: s for s in overview["by_status"]}
    assert by_status["To Do"] == {"category": "todo", "name": "To Do", "count": 1}
    assert by_status["In Progress"]["count"] == 1
    assert by_status["Done"]["count"] == 2
    assert [s["category"] for s in overview["by_status"]] == ["todo", "in_progress", "done"]
    [it_desk] = overview["by_desk"]
    assert it_desk["project"] == {"key": "IT", "name": "IT help"}
    assert it_desk["open"] == 2

    # A global admin sees both desks, and the ticket without a client last among equals.
    everything = ok(desk.boss_api.get("/support/overview"))
    assert everything["totals"]["open"] == 3
    assert [d["project"]["key"] for d in everything["by_desk"]] == ["IT", "HR"]
    all_clients = everything["by_client"]
    assert len(all_clients) == 3
    assert all_clients[1]["client"] is None
    assert all_clients[1]["open"] == 1

    # Someone on neither desk sees nothing of them.
    outsider = signed_in(app, make_user(db, "outsider@example.com"))
    nothing = ok(outsider.get("/support/overview"))
    assert nothing == {
        "totals": {"open": 0, "closed": 0, "breached": 0},
        "by_client": [],
        "by_status": [],
        "by_desk": [],
    }
    assert desk.requester_api.get("/support/overview").status_code == 403


def test_the_overview_lists_desks_without_tickets(app: FastAPI, db: Session) -> None:
    desk = set_up(app, db)
    overview = ok(desk.agent_api.get("/support/overview"))
    assert overview["by_desk"] == [
        {"project": {"key": "IT", "name": "IT help"}, "open": 0, "closed": 0, "breached": 0}
    ]


def second_desk(app: FastAPI, db: Session) -> tuple[Api, str]:
    """A desk the agent is not a member of: its lead's session and its request type."""
    hr_lead = make_user(db, "hr@example.com", "Hari HR")
    make_project(db, "HR", {hr_lead: "admin"}, name="People help")
    hr_api = signed_in(app, hr_lead)
    ok(hr_api.patch("/projects/HR/service-desk", json={"enabled": True}))
    hr_type = ok(hr_api.post("/projects/HR/request-types", json={"name": "Payslip"}), 201)
    return hr_api, hr_type["id"]


def test_the_desks_list_names_the_desks_a_person_can_see(app: FastAPI, db: Session) -> None:
    desk = set_up(app, db)
    hr_api, hr_type = second_desk(app, db)
    # A plain project is not a desk; a desk whose portal was turned off after tickets were
    # raised still is one; so is an archived desk with tickets.
    make_project(db, "APP", {desk.agent: "member"}, name="App build")
    make_project(db, "OLD", {desk.agent: "admin"}, name="alpha desk")
    ok(desk.agent_api.patch("/projects/OLD/service-desk", json={"enabled": True}))
    old_type = ok(desk.agent_api.post("/projects/OLD/request-types", json={"name": "Any"}), 201)
    raise_ticket(desk.requester_api, old_type["id"], "Before it closed", "OLD")
    ok(desk.agent_api.patch("/projects/OLD/service-desk", json={"enabled": False}))

    assert ok(desk.agent_api.get("/support/desks")) == [
        {"key": "OLD", "name": "alpha desk"},
        {"key": "IT", "name": "IT help"},
    ]
    assert ok(hr_api.get("/support/desks")) == [{"key": "HR", "name": "People help"}]
    assert [d["key"] for d in ok(desk.boss_api.get("/support/desks"))] == ["OLD", "IT", "HR"]
    # The same desks as the overview lists.
    overview = ok(desk.boss_api.get("/support/overview"))
    assert [d["project"]["key"] for d in overview["by_desk"]] == ["OLD", "IT", "HR"]

    outsider = signed_in(app, make_user(db, "outsider@example.com"))
    assert ok(outsider.get("/support/desks")) == []
    assert desk.requester_api.get("/support/desks").status_code == 403
    raise_ticket(desk.requester_api, hr_type, "Payslip missing", "HR")
    assert [d["key"] for d in ok(desk.agent_api.get("/support/desks"))] == ["OLD", "IT"]


def test_a_clients_open_tickets_on_every_desk_come_in_one_answer(
    app: FastAPI, db: Session, database: Database
) -> None:
    desk = set_up(app, db)
    hr_api, hr_type = second_desk(app, db)
    acme = make_client(db, "Acme")
    beta = make_client(db, "Beta")
    for n in range(1, 6):
        raise_ticket(desk.requester_api, desk.type_id, f"IT {n}")
    raise_ticket(desk.requester_api, hr_type, "Payslip missing", "HR")
    for key in ("IT-1", "IT-2", "IT-3", "IT-5"):
        ok(desk.agent_api.patch(f"/issues/{key}/ticket", json={"client_id": str(acme.id)}))
    ok(desk.agent_api.patch("/issues/IT-4/ticket", json={"client_id": str(beta.id)}))
    ok(hr_api.patch("/issues/HR-1/ticket", json={"client_id": str(acme.id)}))
    # IT-3 is resolved and IT-5 deleted: neither is an open ticket. IT-2 is due before IT-1.
    done = statuses(db, desk.project)["Done"]
    ok(desk.agent_api.patch("/issues/IT-3", json={"status_id": str(done.id)}))
    edit(database, "IT-5", lambda _, issue: setattr(issue, "deleted_at", datetime.now(UTC)))
    edit(
        database,
        "IT-2",
        lambda ticket, _: setattr(
            ticket, "first_response_due_at", datetime.now(UTC) - timedelta(hours=1)
        ),
    )

    def keys(api: Api, query: str) -> dict[str, list[str]]:
        answer = ok(api.get(f"/support/client-tickets?{query}"))
        return {
            d["project"]["key"]: [i["issue"]["key"] for i in d["items"]] for d in answer["desks"]
        }

    # The agent sees their own desk only, in the queue's order; a global admin both desks.
    assert keys(desk.agent_api, f"client_id={acme.id}") == {"IT": ["IT-2", "IT-1"]}
    assert keys(desk.boss_api, f"client_id={acme.id}") == {"IT": ["IT-2", "IT-1"], "HR": ["HR-1"]}
    assert keys(desk.agent_api, f"client_id={beta.id}") == {"IT": ["IT-4"]}
    assert keys(desk.agent_api, "client_id=none") == {}
    ok(desk.agent_api.patch("/issues/IT-4/ticket", json={"client_id": None}))
    assert keys(desk.agent_api, "client_id=none") == {"IT": ["IT-4"]}
    assert keys(desk.agent_api, f"client_id={uuid.uuid4()}") == {}

    # The items are the queue's items, and the desks come by name.
    answer = ok(desk.boss_api.get(f"/support/client-tickets?client_id={acme.id}"))
    assert [d["project"] for d in answer["desks"]] == [
        {"key": "IT", "name": "IT help"},
        {"key": "HR", "name": "People help"},
    ]
    assert [d["more"] for d in answer["desks"]] == [False, False]
    queue = ok(desk.agent_api.get(f"/projects/IT/queue?view=open&client_id={acme.id}"))
    assert answer["desks"][0]["items"] == queue["items"]

    # `limit` is per desk; `more` says the desk has others.
    cut = ok(desk.boss_api.get(f"/support/client-tickets?client_id={acme.id}&limit=1"))
    assert [(d["project"]["key"], len(d["items"]), d["more"]) for d in cut["desks"]] == [
        ("IT", 1, True),
        ("HR", 1, False),
    ]
    assert cut["desks"][0]["items"][0]["issue"]["key"] == "IT-2"

    assert first_field(desk.agent_api.get("/support/client-tickets")) == "client_id"
    assert first_field(desk.agent_api.get("/support/client-tickets?client_id=x")) == "client_id"
    for bad in ("limit=0", "limit=101"):
        response = desk.agent_api.get(f"/support/client-tickets?client_id=none&{bad}")
        assert response.status_code == 422
    assert desk.requester_api.get("/support/client-tickets?client_id=none").status_code == 403


def test_the_overview_filters_by_local_creation_date(
    app: FastAPI, db: Session, database: Database
) -> None:
    desk = set_up(app, db)
    raise_ticket(desk.requester_api, desk.type_id, "Old")
    raise_ticket(desk.requester_api, desk.type_id, "New")
    # Asia/Kathmandu is UTC+5:45: 2026-11-30 20:00 UTC is already 1 December there.
    edit(
        database,
        "IT-1",
        lambda ticket, _: setattr(ticket, "created_at", datetime(2026, 11, 30, 18, tzinfo=UTC)),
    )
    edit(
        database,
        "IT-2",
        lambda ticket, _: setattr(ticket, "created_at", datetime(2026, 11, 30, 20, tzinfo=UTC)),
    )

    def open_count(query: str) -> int:
        return ok(desk.agent_api.get(f"/support/overview{query}"))["totals"]["open"]

    assert open_count("") == 2
    assert open_count("?from=2026-12-01") == 1
    assert open_count("?to=2026-11-30") == 1
    assert open_count("?from=2026-11-30&to=2026-11-30") == 1
    assert open_count("?from=2026-12-02") == 0
    assert first_field(desk.agent_api.get("/support/overview?from=yesterday")) == "from"
    backwards = desk.agent_api.get("/support/overview?from=2026-12-02&to=2026-12-01")
    assert first_field(backwards) == "to"


# --- 6. SLA report ------------------------------------------------------------------------
def test_the_sla_report_lists_targets_that_crossed_their_sla(
    app: FastAPI, db: Session, database: Database, settings: Settings
) -> None:
    desk = set_up(app, db)
    acme = make_client(db, "Acme")
    for n in range(1, 5):
        raise_ticket(desk.requester_api, desk.type_id, f"Ticket {n}")
    now = datetime.now(UTC)
    # IT-1 (L1, Acme): first response answered 3 hours late; resolution 10 hours overdue.
    ok(desk.agent_api.patch("/issues/IT-1/ticket", json={"client_id": str(acme.id)}))

    def late_reply(ticket: Ticket, _: Issue) -> None:
        ticket.first_response_due_at = now - timedelta(hours=20)
        ticket.first_responded_at = now - timedelta(hours=17)
        ticket.resolution_due_at = now - timedelta(hours=10)

    edit(database, "IT-1", late_reply)
    # IT-2 (L2): first response 5 hours overdue.
    ok(desk.agent_api.patch("/issues/IT-2/ticket", json={"level": "L2"}))
    edit(
        database,
        "IT-2",
        lambda ticket, _: setattr(ticket, "first_response_due_at", now - timedelta(hours=5)),
    )

    # IT-3 (L1): resolved in time; IT-4: on track.
    def in_time(ticket: Ticket, issue: Issue) -> None:
        ticket.resolution_due_at = now - timedelta(hours=1)
        issue.resolved_at = now - timedelta(hours=2)
        ticket.first_responded_at = ticket.created_at

    edit(database, "IT-3", in_time)

    report = ok(desk.agent_api.get("/support/sla-report"))
    items = report["items"]
    assert [f"{i['issue']['key']}:{i['target']}" for i in items] == [
        "IT-1:resolution",
        "IT-1:first_response",
        "IT-2:first_response",
    ]
    missed = items[1]
    assert missed["state"] == "missed"
    assert missed["overdue_hours"] == 3.0
    assert missed["met_at"] is not None
    assert missed["client"]["name"] == "Acme"
    assert missed["level"] == "L1"
    assert missed["issue"]["title"] == "Ticket 1"
    assert missed["issue"]["status"]["category"] == "todo"
    # The desk's name and the status's name are different columns of the same row.
    assert missed["project"] == {"key": "IT", "name": "IT help"}
    assert missed["issue"]["status"]["name"] != "IT help"
    breached = items[0]
    assert breached["state"] == "breached"
    assert breached["overdue_hours"] == 10.0
    assert breached["met_at"] is None
    assert items[2]["overdue_hours"] == 5.0
    assert items[2]["client"] is None
    assert report["summary"] == {"L1": 2, "L2": 1, "L3": 0}
    assert report["total"] == 3

    # One page at a time: the total and the summary still count every item.
    page = ok(desk.agent_api.get("/support/sla-report?limit=2"))
    assert [i["issue"]["key"] for i in page["items"]] == ["IT-1", "IT-1"]
    assert page["total"] == 3 and page["summary"] == report["summary"]
    rest = ok(desk.agent_api.get("/support/sla-report?limit=2&offset=2"))
    assert [i["issue"]["key"] for i in rest["items"]] == ["IT-2"] and rest["total"] == 3
    assert ok(desk.agent_api.get("/support/sla-report?offset=3"))["items"] == []
    for bad in ("limit=0", "limit=1001", "offset=-1", "offset=1000001"):
        assert desk.agent_api.get(f"/support/sla-report?{bad}").status_code == 422

    def count(query: str) -> int:
        return len(ok(desk.agent_api.get(f"/support/sla-report{query}"))["items"])

    assert count("?level=L2") == 1
    assert count(f"?client_id={acme.id}") == 2
    assert count("?client_id=none") == 1
    assert count("?project_key=it") == 3
    assert count("?project_key=HR") == 0
    due_day = iso(local_date(settings, now - timedelta(hours=20)))
    on_day = ok(desk.agent_api.get(f"/support/sla-report?from={due_day}&to={due_day}"))
    assert any(
        i["target"] == "first_response" and i["issue"]["key"] == "IT-1" for i in on_day["items"]
    )
    assert count(f"?from={iso(today(settings) + timedelta(days=1))}") == 0
    assert first_field(desk.agent_api.get("/support/sla-report?level=L0")) == "level"
    assert first_field(desk.agent_api.get("/support/sla-report?client_id=x")) == "client_id"
    backwards = desk.agent_api.get("/support/sla-report?from=2026-12-02&to=2026-12-01")
    assert first_field(backwards) == "to"

    # Only desks the person can see.
    outsider = signed_in(app, make_user(db, "outsider@example.com"))
    hidden = ok(outsider.get("/support/sla-report"))
    assert hidden == {"items": [], "summary": {"L1": 0, "L2": 0, "L3": 0}, "total": 0}
    assert len(ok(desk.boss_api.get("/support/sla-report"))["items"]) == 3
    assert desk.requester_api.get("/support/sla-report").status_code == 403


# --- 7. time report -----------------------------------------------------------------------
def test_the_time_report_splits_support_and_implementation_by_client(
    app: FastAPI, db: Session, settings: Settings
) -> None:
    desk = set_up(app, db)
    acme = make_client(db, "Acme")
    beta = make_client(db, "Beta")
    raise_ticket(desk.requester_api, desk.type_id)
    ok(desk.agent_api.patch("/issues/IT-1/ticket", json={"client_id": str(acme.id)}))
    # An implementation project for Beta, and a plain issue on the desk (no project client).
    app_project = make_project(db, "APP", {desk.agent: "member", desk.admin: "member"})
    set_project_client(db, app_project, beta)
    ok(desk.agent_api.post("/projects/APP/issues", json={"title": "Build login"}), 201)
    ok(desk.agent_api.post("/projects/IT/issues", json={"title": "Desk housekeeping"}), 201)

    day = today(settings)
    yesterday = day - timedelta(days=1)

    def log(api: Api, key: str, hours: float, on: date) -> None:
        body = {"hours": hours, "log_date": iso(on)}
        ok(api.post(f"/issues/{key}/time-logs", json=body), 201)

    log(desk.agent_api, "IT-1", 1.25, yesterday)
    log(desk.agent_api, "IT-1", 0.33, yesterday)
    log(desk.agent_api, "APP-1", 3, yesterday)
    log(desk.agent_api, "IT-2", 0.5, day)
    log(desk.admin_api, "IT-1", 2, yesterday)
    log(desk.admin_api, "APP-1", 1.1, day - timedelta(days=40))

    span = f"from={iso(day - timedelta(days=7))}&to={iso(day)}"
    report = ok(desk.boss_api.get(f"/support/time-report?{span}"))
    rows = [
        "|".join(
            (
                r["date"],
                r["user"]["display_name"],
                r["client"]["name"] if r["client"] else "-",
                r["kind"],
                str(r["hours"]),
            )
        )
        for r in report["rows"]
    ]
    assert rows == [
        f"{iso(yesterday)}|Agent Smith|Acme|support|1.58",
        f"{iso(yesterday)}|Agent Smith|Beta|implementation|3.0",
        f"{iso(yesterday)}|Desk Lead|Acme|support|2.0",
        f"{iso(day)}|Agent Smith|-|implementation|0.5",
    ]

    days = report["by_user_day"]
    assert len(days) == 3
    agent_yesterday = days[0]
    assert agent_yesterday["user"]["display_name"] == "Agent Smith"
    assert agent_yesterday["support_hours"] == 1.58
    assert agent_yesterday["implementation_hours"] == 3.0
    assert agent_yesterday["total_hours"] == 4.58
    assert [c["client"]["name"] for c in agent_yesterday["clients"]] == ["Acme", "Beta"]
    assert agent_yesterday["clients"][1]["implementation_hours"] == 3.0

    by_client = report["by_client"]
    assert [c["client"]["name"] if c["client"] else "-" for c in by_client] == [
        "Acme",
        "Beta",
        "-",
    ]
    assert by_client[0]["support_hours"] == 3.58
    assert by_client[0]["total_hours"] == 3.58
    assert by_client[1]["implementation_hours"] == 3.0
    assert report["totals"] == {
        "support_hours": 3.58,
        "implementation_hours": 3.5,
        "total_hours": 7.08,
    }

    # Without the detail rows the rest is the same.
    short = ok(desk.boss_api.get(f"/support/time-report?{span}&include_rows=false"))
    assert "rows" not in short
    assert short == {name: value for name, value in report.items() if name != "rows"}

    # Filters: a person (admins only), a client, or no client.
    def total(api: Api, query: str) -> float:
        return ok(api.get(f"/support/time-report?{query}"))["totals"]["total_hours"]

    assert total(desk.boss_api, f"{span}&user_id={desk.admin.id}") == 2.0
    assert total(desk.boss_api, f"{span}&client_id={acme.id}") == 3.58
    assert total(desk.boss_api, f"{span}&client_id=none") == 0.5
    assert total(desk.boss_api, f"from={iso(day - timedelta(days=92))}&to={iso(day)}") == 8.18

    # Everyone else sees only their own time, whatever user_id says.
    own = ok(desk.agent_api.get(f"/support/time-report?{span}&user_id={desk.admin.id}"))
    assert own["totals"]["total_hours"] == 5.08
    assert {r["user"]["id"] for r in own["rows"]} == {str(desk.agent.id)}
    idle = signed_in(app, make_user(db, "idle@example.com"))
    empty = ok(idle.get(f"/support/time-report?{span}"))
    assert empty["rows"] == []
    assert empty["totals"]["total_hours"] == 0.0


def test_the_time_report_leaves_out_deleted_issues(
    app: FastAPI, db: Session, database: Database, settings: Settings
) -> None:
    desk = set_up(app, db)
    raise_ticket(desk.requester_api, desk.type_id)
    day = iso(today(settings))
    body = {"hours": 2, "log_date": day}
    ok(desk.agent_api.post("/issues/IT-1/time-logs", json=body), 201)
    query = f"/support/time-report?from={day}&to={day}"
    assert ok(desk.agent_api.get(query))["totals"]["support_hours"] == 2.0
    edit(database, "IT-1", lambda _, issue: setattr(issue, "deleted_at", datetime.now(UTC)))
    assert ok(desk.agent_api.get(query))["totals"]["total_hours"] == 0.0


def test_the_time_report_needs_a_bounded_range(app: FastAPI, db: Session) -> None:
    api = signed_in(app, make_user(db, "staff@example.com"))
    assert first_field(api.get("/support/time-report?to=2026-12-01")) == "from"
    assert first_field(api.get("/support/time-report?from=2026-12-01")) == "to"
    assert first_field(api.get("/support/time-report?from=2026-12-02&to=2026-12-01")) == "to"
    # 2026-09-01 to 2026-12-02 is 92 days apart; one more is too many.
    ok(api.get("/support/time-report?from=2026-09-01&to=2026-12-02"))
    too_long = api.get("/support/time-report?from=2026-09-01&to=2026-12-03")
    assert too_long.status_code == 422
    assert first_field(too_long) == "to"
    one_day = "/support/time-report?from=2026-12-01&to=2026-12-01"
    assert first_field(api.get(f"{one_day}&client_id=nobody")) == "client_id"
    assert first_field(api.get(f"{one_day}&user_id=nobody")) == "user_id"
    requester = signed_in(app, make_user(db, "asker@example.com", account_type="requester"))
    assert requester.get(one_day).status_code == 403


def test_inactive_clients_can_still_be_assigned(app: FastAPI, db: Session) -> None:
    desk = set_up(app, db)
    old = make_client(db, "Old Co", active=False)
    raise_ticket(desk.requester_api, desk.type_id)
    patched = ok(desk.agent_api.patch("/issues/IT-1/ticket", json={"client_id": str(old.id)}))
    assert patched["client"] == {"id": str(old.id), "name": "Old Co"}
    assert ok(desk.agent_api.get("/clients")) == []
    assert uuid.UUID(patched["client"]["id"]) == old.id


def test_support_reports_are_worked_out_in_the_database(app: FastAPI, db: Session) -> None:
    """Neither report loads the tickets: more tickets mean the same statements, and the long
    texts of an item are never read."""
    from sqlalchemy import event

    desk = set_up(app, db)
    raise_ticket(desk.requester_api, desk.type_id, "Big one")
    statements: list[str] = []

    def note(_c: Any, _cur: Any, statement: str, *_: Any) -> None:
        statements.append(statement)

    def read() -> tuple[Any, Any, list[str]]:
        statements.clear()
        engine = app.state.db.engine
        event.listen(engine, "before_cursor_execute", note)
        try:
            overview = ok(desk.agent_api.get("/support/overview"))
            report = ok(desk.agent_api.get("/support/sla-report"))
        finally:
            event.remove(engine, "before_cursor_execute", note)
        return overview, report, [s for s in statements if "tickets" in s]

    overview, report, with_one = read()
    assert overview["totals"]["open"] == 1 and report["items"] == []
    for n in range(5):
        raise_ticket(desk.requester_api, desk.type_id, f"More {n}")
    overview, _, with_six = read()
    assert overview["totals"]["open"] == 6
    assert with_six == with_one
    counted = [s for s in with_six if "FROM tickets JOIN issues" in s]
    assert counted and all("count(*)" in s for s in counted)
    assert not any("description_md" in s or "search_" in s for s in with_six)


def test_the_overview_keeps_the_tickets_of_a_desk_that_was_switched_off(
    app: FastAPI, db: Session
) -> None:
    desk = set_up(app, db)
    raise_ticket(desk.requester_api, desk.type_id, "Before the desk closed")
    ok(desk.admin_api.patch("/projects/IT/service-desk", json={"enabled": False}))
    overview = ok(desk.agent_api.get("/support/overview"))
    assert overview["totals"]["open"] == 1
    assert overview["by_desk"] == [
        {"project": {"key": "IT", "name": "IT help"}, "open": 1, "closed": 0, "breached": 0}
    ]


def test_the_sla_report_comes_in_pages(app: FastAPI, db: Session, database: Database) -> None:
    desk = set_up(app, db)
    now = datetime.now(UTC)
    for n in range(1, 6):
        raise_ticket(desk.requester_api, desk.type_id, f"Ticket {n}")
        if n == 5:
            ok(desk.agent_api.patch("/issues/IT-5/ticket", json={"level": "L3"}))

        def both_late(ticket: Ticket, _: Issue, hours: int = n) -> None:
            ticket.first_response_due_at = now - timedelta(hours=10 * hours)
            ticket.resolution_due_at = now - timedelta(hours=hours)

        edit(database, f"IT-{n}", both_late)

    def label(item: Any) -> str:
        return f"{item['issue']['key']}:{item['target']}"

    whole = ok(desk.agent_api.get("/support/sla-report"))
    assert whole["total"] == 10 and set(whole) == {"items", "summary", "total"}
    assert whole["summary"] == {"L1": 8, "L2": 0, "L3": 2}
    everything = [label(i) for i in whole["items"]]
    # By level, then the most overdue first.
    assert everything[:3] == ["IT-4:first_response", "IT-3:first_response", "IT-2:first_response"]
    assert everything[-2:] == ["IT-5:first_response", "IT-5:resolution"]

    pages: list[str] = []
    for offset, expected in ((0, 4), (4, 4), (8, 2), (12, 0)):
        page = ok(desk.agent_api.get(f"/support/sla-report?limit=4&offset={offset}"))
        assert len(page["items"]) == expected
        # The counts are of every target, not of the page.
        assert page["total"] == 10 and page["summary"] == whole["summary"]
        pages += [label(i) for i in page["items"]]
    assert pages == everything
    # `offset` alone: the rest of the list, up to the default limit.
    assert [label(i) for i in ok(desk.agent_api.get("/support/sla-report?offset=7"))["items"]] == (
        everything[7:]
    )
    exact = ok(desk.agent_api.get("/support/sla-report?limit=10"))
    assert len(exact["items"]) == 10 and exact["total"] == 10
    # The filters come first, then the page: the total is of the filtered list.
    filtered = ok(desk.agent_api.get("/support/sla-report?level=L3&limit=1&offset=1"))
    assert [label(i) for i in filtered["items"]] == ["IT-5:resolution"]
    assert filtered["total"] == 2 and filtered["summary"] == {"L1": 0, "L2": 0, "L3": 2}

    for bad in ("?limit=0", "?limit=1001", "?limit=x", "?offset=-1", "?offset=1000001"):
        response = desk.agent_api.get(f"/support/sla-report{bad}")
        assert first_field(response) == bad[1:].split("=")[0]
    # The cursor of the first draft of this report is not a parameter: it changes nothing.
    ignored = ok(desk.agent_api.get("/support/sla-report?limit=4&cursor=WyJzbGEiLDRd"))
    assert [label(i) for i in ignored["items"]] == everything[:4]


def test_an_sla_report_page_is_cut_in_the_database(
    app: FastAPI, db: Session, database: Database
) -> None:
    """`limit`, `offset` and `total` are worked out by the database: a page reads its own
    rows only, and the statements are the same however many targets there are."""
    from sqlalchemy import event

    desk = set_up(app, db)
    now = datetime.now(UTC)

    def raise_late(first: int, last: int) -> None:
        for n in range(first, last + 1):
            raise_ticket(desk.requester_api, desk.type_id, f"Ticket {n}")
            edit(
                database,
                f"IT-{n}",
                lambda ticket, _, n=n: setattr(
                    ticket, "resolution_due_at", now - timedelta(hours=n)
                ),
            )

    def read(query: str) -> tuple[Any, list[str], list[Any]]:
        statements: list[str] = []
        parameters: list[Any] = []

        def note(_c: Any, _cur: Any, statement: str, params: Any, *_: Any) -> None:
            if "tickets" in statement:
                statements.append(statement)
                parameters.append(params)

        engine = app.state.db.engine
        event.listen(engine, "before_cursor_execute", note)
        try:
            report = ok(desk.agent_api.get(f"/support/sla-report{query}"))
        finally:
            event.remove(engine, "before_cursor_execute", note)
        return report, statements, parameters

    raise_late(1, 3)
    few, with_three, _ = read("?limit=2&offset=1")
    assert [i["issue"]["key"] for i in few["items"]] == ["IT-2", "IT-1"] and few["total"] == 3
    raise_late(4, 9)
    page, with_nine, parameters = read("?limit=2&offset=1")
    # Most overdue first: IT-9, then IT-8 and IT-7 on this page.
    assert [i["issue"]["key"] for i in page["items"]] == ["IT-8", "IT-7"]
    assert page["total"] == 9 and page["summary"] == {"L1": 9, "L2": 0, "L3": 0}
    assert with_nine == with_three
    # One statement counts the targets by level, one reads the page: nothing reads them all.
    counted, listed = with_nine
    assert "count(*)" in counted and "GROUP BY" in counted
    assert "LIMIT" not in counted and "OFFSET" not in counted
    assert "ORDER BY" in listed and "LIMIT" in listed and "OFFSET" in listed
    assert not any("description_md" in s or "search_" in s for s in with_nine)
    # The page's size and start go to the database as they were asked for.
    assert {2, 1} <= set(parameters[1].values())
    # Past the end nothing is read: the count alone answers.
    past, statements, _ = read("?limit=2&offset=9")
    assert past["items"] == [] and past["total"] == 9
    assert len(statements) == 1 and "count(*)" in statements[0]


def test_the_sla_report_names_the_desk_and_the_status_on_every_page(
    app: FastAPI, db: Session, database: Database
) -> None:
    """Desk and status both have a name: each goes to its own place, whatever the page."""
    desk = set_up(app, db)
    hr_api, hr_type = second_desk(app, db)
    now = datetime.now(UTC)
    for n in range(1, 4):
        raise_ticket(desk.requester_api, desk.type_id, f"Ticket {n}")
    raise_ticket(desk.requester_api, hr_type, "Payslip missing", "HR")
    status = statuses(db, desk.project)
    ok(desk.agent_api.patch("/issues/IT-2", json={"status_id": str(status["In Progress"].id)}))
    ok(desk.agent_api.patch("/issues/IT-3", json={"status_id": str(status["Done"].id)}))
    # Overdue by 4, 3, 2 and 1 hours: IT-1, IT-2, IT-3 (resolved late), HR-1.
    for key, hours in (("IT-1", 4), ("IT-2", 3), ("HR-1", 1)):
        edit(
            database,
            key,
            lambda ticket, _, hours=hours: setattr(
                ticket, "resolution_due_at", now - timedelta(hours=hours)
            ),
        )

    def resolved_late(ticket: Ticket, issue: Issue) -> None:
        assert issue.resolved_at is not None
        ticket.resolution_due_at = issue.resolved_at - timedelta(hours=2)

    edit(database, "IT-3", resolved_late)

    def rows(query: str) -> list[tuple[str, str, str, str, str]]:
        report = ok(desk.boss_api.get(f"/support/sla-report{query}"))
        assert report["total"] == 4 and report["summary"] == {"L1": 4, "L2": 0, "L3": 0}
        return [
            (
                item["issue"]["key"],
                item["issue"]["status"]["name"],
                item["issue"]["status"]["category"],
                item["project"]["name"],
                item["state"],
            )
            for item in report["items"]
        ]

    expected = [
        ("IT-1", "To Do", "todo", "IT help", "breached"),
        ("IT-2", "In Progress", "in_progress", "IT help", "breached"),
        ("IT-3", "Done", "done", "IT help", "missed"),
        ("HR-1", "To Do", "todo", "People help", "breached"),
    ]
    assert rows("") == expected
    assert rows("?limit=2") == expected[:2]
    assert rows("?limit=2&offset=2") == expected[2:]
    assert rows("?limit=1&offset=3") == expected[3:]
    # The desk filter and the page together; the other desk's lead sees only that desk.
    only_hr = ok(hr_api.get("/support/sla-report?limit=1"))
    assert only_hr["total"] == 1 and only_hr["items"][0]["project"] == {
        "key": "HR",
        "name": "People help",
    }
    one_desk = ok(desk.boss_api.get("/support/sla-report?project_key=IT&limit=1&offset=2"))
    assert one_desk["total"] == 3
    assert one_desk["items"][0]["issue"]["key"] == "IT-3"
    assert one_desk["items"][0]["project"] == {"key": "IT", "name": "IT help"}


def test_the_sla_report_filters_by_the_local_due_date(
    app: FastAPI, db: Session, database: Database
) -> None:
    desk = set_up(app, db)
    raise_ticket(desk.requester_api, desk.type_id, "Due on 30 November here")
    raise_ticket(desk.requester_api, desk.type_id, "Due on 1 December here")
    # Asia/Kathmandu is UTC+5:45: 2026-11-30 20:00 UTC is already 1 December there.
    for key, hour in (("IT-1", 18), ("IT-2", 20)):
        edit(
            database,
            key,
            lambda ticket, _, hour=hour: setattr(
                ticket, "resolution_due_at", datetime(2026, 11, 30, hour, tzinfo=UTC)
            ),
        )

    def keys(query: str) -> list[str]:
        report = ok(desk.agent_api.get(f"/support/sla-report{query}"))
        return sorted(i["issue"]["key"] for i in report["items"] if i["target"] == "resolution")

    assert keys("") == ["IT-1", "IT-2"]
    assert keys("?to=2026-11-30") == ["IT-1"]
    assert keys("?from=2026-12-01") == ["IT-2"]
    assert keys("?from=2026-11-30&to=2026-11-30") == ["IT-1"]
    assert keys("?from=2026-12-02") == []
