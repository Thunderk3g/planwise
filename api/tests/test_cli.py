"""The admin command line and demo data."""

from __future__ import annotations

from datetime import timedelta

import pytest
from sqlalchemy import func, select
from sqlalchemy.orm import Session

from app import cli
from app.core.errors import AppError
from app.db import Database
from app.demo import PEOPLE, seed_demo
from app.models import Invite, Issue, Project, ProjectMember, RequestType, Ticket, TimeLog, User
from app.services.common import utcnow


def test_invite_admin_creates_the_feedback_project(
    database: Database, settings, db: Session
) -> None:
    link = cli.invite_admin(settings, database, "first@example.com")
    assert "/accept#token=" in link
    assert db.scalar(select(Project.name).where(Project.key == "FEED")) == "Planwise feedback"
    assert db.scalar(select(Invite.make_admin)) is True


def test_create_user_checks_the_password(database: Database, db: Session) -> None:
    with pytest.raises(AppError) as refused:
        cli.create_user(database, "a@example.com", "A", "short", admin=False)
    assert "at least" in refused.value.message
    cli.create_user(database, "a@example.com", "A", "long enough password", admin=True)
    assert db.scalar(select(User.is_admin).where(User.email == "a@example.com")) is True
    with pytest.raises(SystemExit):
        cli.create_user(database, "A@example.com", "A", "long enough password", admin=False)


def test_create_user_can_make_a_requester(database: Database, db: Session) -> None:
    cli.create_user(
        database, "r@example.com", "R", "long enough password", admin=False, requester=True
    )
    assert db.scalar(select(User.account_type).where(User.email == "r@example.com")) == "requester"
    with pytest.raises(SystemExit):
        cli.create_user(
            database, "s@example.com", "S", "long enough password", admin=True, requester=True
        )


def test_seed_demo_and_e2e_are_repeatable(database: Database, settings, db: Session) -> None:
    assert "demo-requester@example.com" in seed_demo(settings, database, "demo password 1")
    count = db.scalar(select(func.count()).select_from(Issue))
    # The people and the two requesters.
    assert db.scalar(select(func.count()).select_from(User)) == len(PEOPLE) + 2
    assert db.scalar(select(func.count()).select_from(Ticket)) == 6
    assert db.scalar(select(func.count()).select_from(RequestType)) == 3
    assert (db.scalar(select(func.count()).select_from(TimeLog)) or 0) > 0
    assert "(0 new items)" in seed_demo(settings, database, "demo password 1")
    cli.seed_e2e(database)
    cli.seed_e2e(database)
    # seed-e2e adds one issue: the old ticket on its help desk.
    assert db.scalar(select(func.count()).select_from(Issue)) == count + 1
    assert {p for p in db.scalars(select(Project.key))} >= {
        "MKT", "OPS", "FEED", "E2E", "DESK", "APP", "WEB", "EVT",
    }  # fmt: skip


def test_seed_e2e_sets_up_a_help_desk(app, database: Database, db: Session) -> None:
    """What e2e/tests/helpdesk.spec.ts relies on; the .NET seed-e2e makes the same things."""
    from tests.helpers import Api

    cli.seed_e2e(database)
    cli.seed_e2e(database)
    desk = db.scalars(select(Project).where(Project.key == "DESK")).one()
    assert (desk.name, desk.service_desk_enabled) == ("E2E Help desk", True)
    request_type = db.scalars(select(RequestType).where(RequestType.project_id == desk.id)).one()
    assert (request_type.name, request_type.default_level) == ("IT problem", "L1")
    assert (request_type.first_response_hours, request_type.resolution_hours) == (4, 24)
    assert request_type.default_assignee_id is None
    assert db.scalar(select(func.count()).select_from(Ticket)) == 1

    requester = Api(app)
    assert requester.login("e2e-requester@example.com", cli.E2E_PASSWORD).status_code == 200
    assert requester.get("/auth/me").json()["user"]["account_type"] == "requester"
    assert requester.get("/projects").status_code == 403
    assert [d["key"] for d in requester.get("/portal/desks").json()] == ["DESK"]
    mine = requester.get("/portal/tickets").json()
    assert [t["title"] for t in mine] == ["Printer on the second floor is offline"]

    agent = Api(app)
    assert agent.login("e2e-agent@example.com", cli.E2E_PASSWORD).status_code == 200
    assert [p["key"] for p in agent.get("/projects").json()] == ["DESK"]
    queue = agent.get("/projects/DESK/queue?view=breached").json()
    assert [i["issue"]["title"] for i in queue["items"]] == [mine[0]["title"]]
    assert queue["items"][0]["ticket"]["first_response"]["state"] == "breached"
    overview = agent.get("/support/overview").json()
    assert overview["totals"] == {"open": 1, "closed": 0, "breached": 1}
    report = agent.get("/support/sla-report").json()
    assert {i["target"] for i in report["items"]} == {"first_response", "resolution"}
    assert report["summary"] == {"L1": 2, "L2": 0, "L3": 0}


def test_the_demo_flagship_project_is_part_way_through(
    app, database: Database, settings, db: Session
) -> None:
    from tests.helpers import Api

    seed_demo(settings, database, "demo password 1")
    api = Api(app)
    assert api.login("demo-admin@example.com", "demo password 1").status_code == 200
    outline = api.get("/projects/APP/outline").json()
    assert [p["name"] for p in outline["phases"]] == [
        "Discovery and design",
        "Build",
        "Test and launch",
    ]
    assert len(outline["task_lists"]) == 6
    assert 40 <= len(outline["tasks"]) <= 60
    assert len(outline["dependencies"]) >= 10
    percent = [p["rollup"]["percent_complete"] for p in outline["phases"]]
    assert percent[0] > 80 and 0 < percent[1] < 100 and percent[2] == 0
    assert outline["project"]["rollup"]["logged_hours"] > 100
    stats = api.get("/projects/APP/stats").json()
    assert stats["overdue"] and len(stats["hours_by_person"]) >= 5
    home = api.get("/home").json()
    assert home["counts"]["open"] > 0 and home["counts"]["pending_approvals"] > 0
    assert len(api.get("/projects/APP/pages").json()) == 3
    assert len(api.get("/projects/APP/documents").json()) == 3
    assert len(api.get("/projects/APP/fields").json()) == 2
    assert len(api.get("/teams").json()) == 2
    projects = {p["key"]: p for p in api.get("/projects").json()}
    assert projects["WEB"]["group"]["name"] == "Product"
    assert projects["EVT"]["percent_complete"] == 0
    assert projects["MKT"]["owner"]["display_name"] == "Asha Gurung"


def test_main_refuses_demo_data_in_production(monkeypatch: pytest.MonkeyPatch, settings) -> None:
    production = settings.model_copy(update={"planwise_env": "production"})
    monkeypatch.setattr(cli, "get_settings", lambda: production)
    assert cli.main(["seed-demo"]) == 2
    assert cli.main(["seed-e2e"]) == 2
    assert cli.main(["seed-load"]) == 2


def test_seed_load_gives_each_person_an_account(database: Database, db: Session) -> None:
    cli.seed_load(database, 3)
    cli.seed_load(database, 3)
    emails = set(db.scalars(select(User.email).where(User.email.like("load-%"))))
    assert emails == {"load-01@example.com", "load-02@example.com", "load-03@example.com"}


def test_the_demo_requester_sees_their_tickets_in_the_portal(
    app, database: Database, settings, db: Session
) -> None:
    from tests.helpers import Api

    seed_demo(settings, database, "demo password 1")
    requester = Api(app)
    assert requester.login("demo-requester@example.com", "demo password 1").status_code == 200
    assert requester.user is not None and requester.user["account_type"] == "requester"
    assert requester.get("/projects").status_code == 403

    desks = requester.get("/portal/desks").json()
    assert [d["key"] for d in desks] == ["OPS"]
    assert len(desks[0]["request_types"]) == 3

    tickets = {t["title"]: t for t in requester.get("/portal/tickets?state=all").json()}
    assert len(tickets) == 4
    assert len(requester.get("/portal/tickets").json()) == 3  # open only

    fresh = tickets["Printer on the second floor jams every morning"]
    assert fresh["status"]["category"] == "todo"
    assert fresh["waiting_on"] == "agent"

    mail = tickets["Email on my phone stopped syncing"]
    assert mail["waiting_on"] == "requester"
    detail = requester.get(f"/portal/tickets/{mail['key']}").json()
    assert [c["is_agent"] for c in detail["comments"]] == [True]  # the internal note is hidden

    headset = tickets["Order a headset for calls"]
    assert headset["resolved"] is True
    assert requester.get(f"/portal/tickets/{headset['key']}").json()["satisfaction"] == 5

    # The agent sees the internal note and the SLA states in the queue.
    agent = Api(app)
    assert agent.login("chandra@example.com", "demo password 1").status_code == 200
    comments = agent.get(f"/issues/{mail['key']}/comments").json()
    assert [c["is_internal"] for c in comments] == [False, True]
    # Gita's four tickets and two from a second client.
    queue = agent.get("/projects/OPS/queue?view=open").json()
    assert len(queue["items"]) == 4
    assert queue["counts"]["breached"] == 2
    assert queue["counts"]["waiting_on_requester"] == 2
    resolved = agent.get("/projects/OPS/queue?view=resolved").json()["items"]
    assert len(resolved) == 2
    ticket = next(
        i["ticket"] for i in resolved if i["issue"]["title"] == "Order a headset for calls"
    )
    assert ticket["first_response"]["state"] == "met"
    assert ticket["resolution"]["state"] == "met"

    # Not a member of the desk project.
    requester_id = db.scalar(select(User.id).where(User.email == "demo-requester@example.com"))
    assert db.scalar(select(ProjectMember).where(ProjectMember.user_id == requester_id)) is None


def test_the_support_reports_have_demo_data(app, database: Database, settings) -> None:
    from app.demo_support import CLIENTS
    from tests.helpers import Api

    seed_demo(settings, database, "demo password 1")
    admin = Api(app)
    assert admin.login("demo-admin@example.com", "demo password 1").status_code == 200
    clients = {c["name"]: c for c in admin.get("/admin/clients").json()}
    assert sorted(clients) == sorted(name for name, _ in CLIENTS)
    assert clients["Everest Insurance"]["user_count"] == 1
    assert clients["Everest Insurance"]["project_count"] == 1
    assert clients["Everest Insurance"]["open_tickets"] == 3
    assert clients["Himalayan Bank"]["open_tickets"] == 1

    desk = admin.get("/projects/OPS/service-desk").json()
    assert desk["levels"][0]["resolution_hours"] == 24
    assert [c["display_name"] for c in desk["escalation_contacts"]] == ["Sita Admin"]
    types = {t["name"]: t for t in desk["request_types"]}
    assert types["New starter setup"]["default_level"] == "L2"

    overview = admin.get("/support/overview").json()
    assert overview["totals"] == {"open": 4, "closed": 2, "breached": 3}
    assert [c["client"]["name"] for c in overview["by_client"]] == [
        "Everest Insurance",
        "Himalayan Bank",
    ]

    sla = admin.get("/support/sla-report").json()
    assert len(sla["items"]) == 3
    assert any(i["state"] == "missed" and i["overdue_hours"] == 2.0 for i in sla["items"])
    assert sla["summary"] == {"L1": 1, "L2": 2, "L3": 0}

    today = utcnow().astimezone(settings.tz).date()
    report = admin.get(f"/support/time-report?from={today - timedelta(days=30)}&to={today}").json()
    assert report["totals"]["support_hours"] == 8.5
    assert report["totals"]["implementation_hours"] > 0
    by_client = {c["client"]["name"]: c for c in report["by_client"] if c["client"] is not None}
    assert by_client["Everest Insurance"]["implementation_hours"] > 0
    assert by_client["Himalayan Bank"]["support_hours"] == 7.0
    assert by_client["Everest Insurance"]["support_hours"] == 1.5
