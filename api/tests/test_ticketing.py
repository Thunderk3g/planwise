"""The service desk and the requester portal (docs/ticketing.md)."""

from __future__ import annotations

import uuid
from dataclasses import dataclass
from datetime import UTC, datetime, timedelta
from typing import Any

from fastapi import FastAPI
from sqlalchemy import select
from sqlalchemy.orm import Session

from app.config import Settings
from app.db import Database
from app.models import Comment, Issue, Notification, Project, Ticket, User
from app.services.tickets import sla_breach_alerts, sla_state
from tests.helpers import Api, make_project, make_user, signed_in, statuses

CREATED = datetime(2026, 1, 1, 8, 0, tzinfo=UTC)


def test_no_target_is_none() -> None:
    assert sla_state(CREATED, None, None, CREATED + timedelta(hours=1)) == "none"


def test_sla_states_follow_the_clock() -> None:
    due = CREATED + timedelta(hours=8)
    assert sla_state(CREATED, due, None, CREATED + timedelta(hours=5)) == "on_track"
    assert sla_state(CREATED, due, None, CREATED + timedelta(hours=7)) == "at_risk"
    assert sla_state(CREATED, due, None, CREATED + timedelta(hours=9)) == "breached"
    assert sla_state(CREATED, due, CREATED + timedelta(hours=2), CREATED + timedelta(hours=9)) == (
        "met"
    )
    assert sla_state(
        CREATED, due, CREATED + timedelta(hours=10), CREATED + timedelta(hours=11)
    ) == ("missed")


@dataclass
class Desk:
    admin: User
    agent: User
    requester: User
    project: Project
    type_id: str
    admin_api: Api
    agent_api: Api
    requester_api: Api


def set_up(
    app: FastAPI,
    db: Session,
    first_response_hours: int | None = 4,
    resolution_hours: int | None = 24,
) -> Desk:
    admin = make_user(db, "lead@example.com", "Desk Lead")
    agent = make_user(db, "agent@example.com", "Agent Smith")
    requester = make_user(db, "asker@example.com", "Asha Asker", account_type="requester")
    project = make_project(db, "IT", {admin: "admin", agent: "member"}, name="IT help")
    admin_api = signed_in(app, admin)
    response = admin_api.patch(
        "/projects/IT/service-desk", json={"enabled": True, "portal_intro": "We fix **laptops**."}
    )
    assert response.status_code == 200, response.text
    response = admin_api.post(
        "/projects/IT/request-types",
        json={
            "name": "Laptop problem",
            "description": "Hardware or software",
            "form_hint": "Tell us the **asset tag**.",
            "default_priority": 2,
            "first_response_hours": first_response_hours,
            "resolution_hours": resolution_hours,
        },
    )
    assert response.status_code == 201, response.text
    return Desk(
        admin,
        agent,
        requester,
        project,
        response.json()["id"],
        admin_api,
        signed_in(app, agent),
        signed_in(app, requester),
    )


def raise_ticket(
    desk: Desk, title: str = "Screen flickers", description: str = "Since Monday"
) -> dict[str, Any]:
    response = desk.requester_api.post(
        "/portal/desks/IT/tickets",
        json={"request_type_id": desk.type_id, "title": title, "description": description},
    )
    assert response.status_code == 201, response.text
    return response.json()


def test_desks_list_only_enabled_desks_with_active_types(app: FastAPI, db: Session) -> None:
    desk = set_up(app, db)
    make_project(db, "HR")
    desks = desk.requester_api.get("/portal/desks").json()
    assert len(desks) == 1
    only = desks[0]
    assert only["key"] == "IT"
    assert "<strong>laptops</strong>" in only["portal_intro_html"]
    assert only["request_types"][0]["name"] == "Laptop problem"

    response = desk.admin_api.delete(f"/projects/IT/request-types/{desk.type_id}")
    assert response.status_code == 204
    assert desk.requester_api.get("/portal/desks").json() == []


def test_requester_accounts_only_reach_the_portal(app: FastAPI, db: Session) -> None:
    desk = set_up(app, db)
    assert desk.requester_api.get("/projects").status_code == 403
    assert desk.requester_api.get("/projects/IT/queue").status_code == 403
    assert desk.requester_api.get("/portal/tickets").status_code == 200


def test_raising_a_ticket_creates_an_issue_with_sla_targets(app: FastAPI, db: Session) -> None:
    desk = set_up(app, db)
    ticket = raise_ticket(desk)
    assert ticket["key"] == "IT-1"
    assert ticket["waiting_on"] == "agent"
    assert ticket["status"]["category"] == "todo"
    assert ticket["request_type"]["name"] == "Laptop problem"
    assert ticket["resolved"] is False

    issue = desk.agent_api.get("/issues/IT-1").json()
    assert issue["priority"] == 2
    assert issue["reporter"]["id"] == str(desk.requester.id)
    info = issue["ticket"]
    assert info["requester"]["email"] == "asker@example.com"
    assert info["first_response"]["state"] == "on_track"
    assert info["resolution"]["state"] == "on_track"

    # Nobody is the default assignee, so the desk admin hears about it.
    db.expire_all()
    note = db.scalars(select(Notification).where(Notification.kind == "ticket_created")).one()
    assert note.user_id == desk.admin.id


def test_ticket_input_is_validated(app: FastAPI, db: Session) -> None:
    desk = set_up(app, db)
    api = desk.requester_api
    wrong_type = {"request_type_id": str(uuid.uuid4()), "title": "x"}
    assert api.post("/portal/desks/IT/tickets", json=wrong_type).status_code == 422
    no_title = {"request_type_id": desk.type_id, "title": "  "}
    assert api.post("/portal/desks/IT/tickets", json=no_title).status_code == 422
    not_a_desk = {"request_type_id": desk.type_id, "title": "x"}
    assert api.post("/portal/desks/NOPE/tickets", json=not_a_desk).status_code == 404


def test_people_see_only_their_own_tickets(app: FastAPI, db: Session) -> None:
    desk = set_up(app, db)
    raise_ticket(desk)
    other = signed_in(app, make_user(db, "other@example.com", account_type="requester"))
    assert other.get("/portal/tickets/IT-1").status_code == 404
    assert other.get("/portal/tickets?state=all").json() == []
    assert len(desk.requester_api.get("/portal/tickets").json()) == 1
    assert desk.requester_api.get("/portal/tickets?state=closed").json() == []
    assert desk.requester_api.get("/portal/tickets?state=bogus").status_code == 422


def test_a_request_sent_twice_with_one_request_id_is_one_ticket(app: FastAPI, db: Session) -> None:
    """A form sent again after a timeout must not raise a second ticket."""
    desk = set_up(app, db)
    form = {"request_type_id": desk.type_id, "title": "Laptop is dead", "request_id": "form-0001"}
    first = desk.requester_api.post("/portal/desks/IT/tickets", json=form)
    assert first.status_code == 201, first.text
    again = desk.requester_api.post("/portal/desks/IT/tickets", json=form)
    assert again.status_code == 200, again.text
    assert again.json()["key"] == first.json()["key"] == "IT-1"
    assert len(desk.requester_api.get("/portal/tickets").json()) == 1
    # The desk was told about one ticket, not two.
    told = db.scalars(select(Notification).where(Notification.kind == "ticket_created")).all()
    assert len({n.user_id for n in told}) == len(told) > 0

    # Another id, or none, is another ticket, even with the same words.
    other = desk.requester_api.post(
        "/portal/desks/IT/tickets", json={**form, "request_id": "form-0002"}
    )
    plain = desk.requester_api.post(
        "/portal/desks/IT/tickets", json={k: v for k, v in form.items() if k != "request_id"}
    )
    assert [other.status_code, plain.status_code] == [201, 201]
    assert [other.json()["key"], plain.json()["key"]] == ["IT-2", "IT-3"]

    # The id belongs to the person who sent it: someone else's same id is their own ticket.
    colleague = signed_in(app, make_user(db, "other@example.com", account_type="requester"))
    theirs = colleague.post("/portal/desks/IT/tickets", json=form)
    assert theirs.status_code == 201 and theirs.json()["key"] == "IT-4"

    # A deleted ticket is not handed back: the form raises a new one.
    issue = db.scalars(select(Issue).where(Issue.number == 1)).one()
    issue.deleted_at = datetime.now(UTC)
    db.commit()
    renewed = desk.requester_api.post("/portal/desks/IT/tickets", json=form)
    assert renewed.status_code == 201 and renewed.json()["key"] == "IT-5"

    for bad in ("short", "has spaces in it", "x" * 65):
        refused = desk.requester_api.post(
            "/portal/desks/IT/tickets", json={**form, "request_id": bad}
        )
        assert refused.status_code == 422


def test_my_tickets_come_in_pages_with_a_total(app: FastAPI, db: Session) -> None:
    """The list says how many tickets there are, and every one can be reached page by page."""
    desk = set_up(app, db)
    for n in range(1, 6):
        raise_ticket(desk, f"Ticket {n}")
    api = desk.requester_api

    everything = api.get("/portal/tickets")  # as before: no parameters, the whole list
    assert everything.headers["x-total-count"] == "5"
    keys = [t["key"] for t in everything.json()]
    assert sorted(keys) == ["IT-1", "IT-2", "IT-3", "IT-4", "IT-5"]

    first = api.get("/portal/tickets", params={"limit": 2})
    rest = api.get("/portal/tickets", params={"limit": 2, "offset": 2})
    last = api.get("/portal/tickets", params={"limit": 2, "offset": 4})
    assert [first.headers["x-total-count"], last.headers["x-total-count"]] == ["5", "5"]
    assert [t["key"] for t in [*first.json(), *rest.json(), *last.json()]] == keys
    assert api.get("/portal/tickets", params={"offset": 5}).json() == []

    # The total follows the state filter, and counts only the person's own tickets.
    closed = api.get("/portal/tickets", params={"state": "closed", "limit": 1})
    assert closed.json() == [] and closed.headers["x-total-count"] == "0"
    other = signed_in(app, make_user(db, "other@example.com", account_type="requester"))
    assert other.get("/portal/tickets?state=all").headers["x-total-count"] == "0"

    for bad in ({"limit": 0}, {"limit": 501}, {"offset": -1}):
        assert api.get("/portal/tickets", params=bad).status_code == 422


def test_internal_notes_stay_out_of_the_portal(app: FastAPI, db: Session) -> None:
    desk = set_up(app, db)
    raise_ticket(desk)
    issue = db.scalars(select(Issue)).one()
    db.add_all(
        [
            Comment(
                issue_id=issue.id,
                author_id=desk.agent.id,
                body_md="Secret: replace the panel",
                is_internal=True,
            ),
            Comment(issue_id=issue.id, author_id=desk.agent.id, body_md="Can you send a photo?"),
        ]
    )
    db.commit()
    ticket = desk.requester_api.get("/portal/tickets/IT-1").json()
    assert len(ticket["comments"]) == 1
    comment = ticket["comments"][0]
    assert comment["body"] == "Can you send a photo?"
    assert comment["is_agent"] is True


def test_a_requester_reply_reopens_a_resolved_ticket(app: FastAPI, db: Session) -> None:
    desk = set_up(app, db)
    raise_ticket(desk)
    resolved = desk.requester_api.post("/portal/tickets/IT-1/resolve")
    assert resolved.status_code == 200, resolved.text
    assert resolved.json()["resolved"] is True
    assert desk.requester_api.post("/portal/tickets/IT-1/resolve").status_code == 409

    reply = desk.requester_api.post("/portal/tickets/IT-1/comments", json={"body": "It's back"})
    assert reply.status_code == 201, reply.text
    assert reply.json()["is_agent"] is False
    blank = desk.requester_api.post("/portal/tickets/IT-1/comments", json={"body": " "})
    assert blank.status_code == 422
    ticket = desk.requester_api.get("/portal/tickets/IT-1").json()
    assert ticket["resolved"] is False
    assert ticket["waiting_on"] == "agent"


def test_rating_needs_a_resolved_ticket_and_can_change(app: FastAPI, db: Session) -> None:
    desk = set_up(app, db)
    raise_ticket(desk)
    api = desk.requester_api
    assert api.put("/portal/tickets/IT-1/rating", json={"satisfaction": 5}).status_code == 409
    assert api.post("/portal/tickets/IT-1/resolve").status_code == 200
    assert api.put("/portal/tickets/IT-1/rating", json={"satisfaction": 6}).status_code == 422
    assert api.put("/portal/tickets/IT-1/rating", json={"satisfaction": 3}).status_code == 200
    rated = api.put(
        "/portal/tickets/IT-1/rating", json={"satisfaction": 5, "comment": "Quick, thanks"}
    )
    assert rated.status_code == 200, rated.text
    assert rated.json()["satisfaction"] == 5
    info = desk.agent_api.get("/issues/IT-1").json()["ticket"]
    assert info["satisfaction_comment"] == "Quick, thanks"
    assert info["resolution"]["state"] == "met"


def test_agent_status_changes_notify_the_requester(app: FastAPI, db: Session) -> None:
    desk = set_up(app, db)
    raise_ticket(desk)
    in_progress = statuses(db, desk.project)["In Progress"]
    response = desk.agent_api.patch("/issues/IT-1", json={"status_id": str(in_progress.id)})
    assert response.status_code == 200, response.text
    db.expire_all()
    note = db.scalars(select(Notification).where(Notification.kind == "ticket_status")).one()
    assert note.user_id == desk.requester.id
    assert note.payload["category"] == "in_progress"


def test_the_queue_sorts_by_urgency_and_counts_views(app: FastAPI, db: Session) -> None:
    desk = set_up(app, db, first_response_hours=4, resolution_hours=48)
    for title in ("First", "Second", "Third"):
        raise_ticket(desk, title)
    # IT-2 is overdue for its first response; IT-3 waits on the requester.
    second = db.scalars(select(Issue).where(Issue.number == 2)).one()
    db.get_one(Ticket, second.id).first_response_due_at = datetime.now(UTC) - timedelta(hours=1)
    third = db.scalars(select(Issue).where(Issue.number == 3)).one()
    db.get_one(Ticket, third.id).waiting_on = "requester"
    third.assignee_id = desk.agent.id
    db.commit()

    queue = desk.agent_api.get("/projects/IT/queue").json()
    keys = [item["issue"]["key"] for item in queue["items"]]
    assert keys[0] == "IT-2"
    assert queue["items"][0]["ticket"]["first_response"]["state"] == "breached"
    counts = queue["counts"]
    assert counts["open"] == 3
    assert counts["unassigned"] == 2
    assert counts["mine"] == 1
    assert counts["breached"] == 1
    assert counts["waiting_on_requester"] == 1

    mine = desk.agent_api.get("/projects/IT/queue?view=mine").json()
    assert mine["items"][0]["issue"]["key"] == "IT-3"
    paged = desk.agent_api.get("/projects/IT/queue?limit=2").json()
    assert len(paged["items"]) == 2
    rest = desk.agent_api.get(f"/projects/IT/queue?limit=2&cursor={paged['next_cursor']}").json()
    assert len(rest["items"]) == 1
    assert rest["next_cursor"] is None
    assert desk.agent_api.get("/projects/IT/queue?view=bogus").status_code == 422
    assert desk.agent_api.get("/projects/IT/queue?cursor=nonsense").status_code == 422
    by_type = desk.agent_api.get(f"/projects/IT/queue?request_type_id={desk.type_id}").json()
    assert len(by_type["items"]) == 3
    for view, expected in (
        ("unassigned", 2),
        ("breached", 1),
        ("waiting_on_requester", 1),
        ("resolved", 0),
    ):
        items = desk.agent_api.get(f"/projects/IT/queue?view={view}").json()["items"]
        assert len(items) == expected, view


def test_only_desk_admins_manage_the_desk(app: FastAPI, db: Session) -> None:
    desk = set_up(app, db)
    agent, admin = desk.agent_api, desk.admin_api
    assert agent.patch("/projects/IT/service-desk", json={"enabled": False}).status_code == 403
    assert agent.post("/projects/IT/request-types", json={"name": "Other"}).status_code == 403
    settings = agent.get("/projects/IT/service-desk").json()
    assert settings["enabled"] is True
    duplicate = admin.post("/projects/IT/request-types", json={"name": "laptop PROBLEM"})
    assert duplicate.status_code == 409
    bad_assignee = admin.post(
        "/projects/IT/request-types",
        json={"name": "Access", "default_assignee_id": str(desk.requester.id)},
    )
    assert bad_assignee.status_code == 422
    updated = admin.patch(
        f"/projects/IT/request-types/{desk.type_id}",
        json={"default_assignee_id": str(desk.agent.id), "resolution_hours": None},
    )
    assert updated.status_code == 200, updated.text
    assert updated.json()["default_assignee"]["display_name"] == "Agent Smith"
    assert updated.json()["resolution_hours"] is None


def test_portal_uploads_attach_to_the_ticket_and_download_through_the_portal(
    app: FastAPI, db: Session
) -> None:
    desk = set_up(app, db)
    upload = desk.requester_api.post(
        "/portal/desks/IT/uploads",
        content=b"Asset tag 1234\n",
        headers={"X-Filename": "tag.txt", "Content-Type": "text/plain"},
    )
    assert upload.status_code == 201, upload.text
    attachment_id = upload.json()["id"]
    url = f"/api/v1/portal/attachments/{attachment_id}/content"
    assert upload.json()["url"] == url
    ticket = raise_ticket(desk, description=f"See [the tag](attachment:{attachment_id})")
    assert [f["filename"] for f in ticket["attachments"]] == ["tag.txt"]
    assert url in ticket["description_html"]
    download = desk.requester_api.get(f"/portal/attachments/{attachment_id}/content")
    assert download.status_code == 200
    assert download.text == "Asset tag 1234\n"

    stranger = signed_in(app, make_user(db, "stranger@example.com", account_type="requester"))
    assert stranger.get(f"/portal/attachments/{attachment_id}/content").status_code == 404


def test_overdue_targets_alert_the_desk_once(
    app: FastAPI, db: Session, database: Database, settings: Settings
) -> None:
    desk = set_up(app, db)
    raise_ticket(desk)
    db.scalars(select(Ticket)).one().first_response_due_at = datetime.now(UTC) - timedelta(
        minutes=5
    )
    db.commit()
    with database.session() as session, session.begin():
        assert sla_breach_alerts(session, settings)["notified"] == 1
    with database.session() as session, session.begin():
        assert sla_breach_alerts(session, settings)["notified"] == 0
    db.expire_all()
    note = db.scalars(select(Notification).where(Notification.kind == "sla_breached")).one()
    assert note.user_id == desk.admin.id
    assert note.payload["target"] == "first_response"
    bell = desk.admin_api.get("/notifications").json()
    texts = [n["text"] for n in bell["items"]]
    assert "IT-1 (L1) missed its first response target: Screen flickers" in texts


def test_requesters_see_ticket_notifications_in_the_portal(app: FastAPI, db: Session) -> None:
    desk = set_up(app, db)
    raise_ticket(desk)
    in_progress = statuses(db, desk.project)["In Progress"]
    response = desk.agent_api.patch("/issues/IT-1", json={"status_id": str(in_progress.id)})
    assert response.status_code == 200, response.text
    assert desk.requester_api.get("/notifications/unread-count").json()["unread"] == 1
    bell = desk.requester_api.get("/notifications").json()
    assert bell["items"][0]["link"] == "/portal/t/IT-1"
    me = desk.requester_api.get("/auth/me").json()
    assert me["user"]["account_type"] == "requester"
