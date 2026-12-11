"""Where the help desk meets the rest of Planwise: requester accounts and the newer staff areas
(reports, meetings, calendar, activity log, AI drafts), internal notes in everything that lists
or exports activity, and ticket time next to time of day, approvals and the Reports area."""

from __future__ import annotations

import io
import json
import zipfile
from datetime import timedelta
from typing import Any

import httpx2
import pytest
from fastapi import FastAPI
from sqlalchemy import select
from sqlalchemy.orm import Session

from app.config import Settings
from app.integrations import http
from app.models import AuditEvent, CalendarEvent, Notification, ProjectMember, User
from app.services.calendar_events import send_reminders
from app.services.common import utcnow
from tests.helpers import make_project, signed_in
from tests.test_support_operations import (
    Desk,
    first_field,
    iso,
    make_client,
    ok,
    raise_ticket,
    set_up,
    today,
)

SECRET = "zebra-crossing-4471"
PUBLIC = "heron-lake-9028"


def talk(desk: Desk) -> None:
    """A ticket with one internal note and one public reply from the agent."""
    raise_ticket(desk.requester_api, desk.type_id)
    note = {"body_md": f"Internal: {SECRET}", "is_internal": True}
    ok(desk.agent_api.post("/issues/IT-1/comments", json=note), 201)
    ok(desk.agent_api.post("/issues/IT-1/comments", json={"body_md": f"Reply: {PUBLIC}"}), 201)


def test_requesters_are_kept_out_of_reports_meetings_calendar_activity_and_ai(
    app: FastAPI, db: Session
) -> None:
    desk = set_up(app, db)
    raise_ticket(desk.requester_api, desk.type_id)
    event = ok(
        desk.agent_api.post(
            "/projects/IT/events", json={"title": "Patch night", "on_date": iso(utcnow().date())}
        ),
        201,
    )
    calls = [
        ("get", "/reports/projects"),
        ("get", "/reports/projects.csv"),
        ("get", "/reports/time"),
        ("get", "/reports/time.csv"),
        ("get", "/projects/IT/reports/status"),
        ("get", "/projects/IT/reports/status.csv"),
        ("get", "/projects/IT/export.csv"),
        ("get", "/support/overview"),
        ("get", "/support/sla-report"),
        ("get", "/support/desks"),
        ("get", "/support/client-tickets?client_id=none"),
        ("get", "/support/time-report?from=2026-01-01&to=2026-01-07"),
        ("get", "/calendar"),
        ("get", "/calendar/events"),
        ("post", "/projects/IT/events"),
        ("patch", f"/projects/IT/events/{event['id']}"),
        ("delete", f"/projects/IT/events/{event['id']}"),
        ("get", "/projects/IT/meetings"),
        ("post", "/projects/IT/meetings"),
        ("post", "/issues/IT-1/ai/description"),
        ("post", "/issues/IT-1/ai/subtasks"),
        ("get", "/issues/IT-1/time-logs"),
        ("post", "/issues/IT-1/time-logs"),
        ("get", "/approvals"),
        ("get", "/admin/activity"),
        ("get", "/admin/activity.csv"),
        ("get", "/admin/activity.xlsx"),
        ("get", "/admin/integrations"),
        ("get", "/admin/clients"),
    ]
    for method, path in calls:
        response = getattr(desk.requester_api, method)(path)
        assert response.status_code == 403, f"{method} {path}: {response.status_code}"
        assert response.json()["error"]["code"] == "forbidden"
    # Their own ticket is still theirs, and the sign-in says there is no AI for them.
    assert ok(desk.requester_api.get("/portal/tickets/IT-1"))["key"] == "IT-1"
    me = ok(desk.requester_api.get("/auth/me"))
    assert me["user"]["account_type"] == "requester"
    assert me["ai"] == {"access": False, "ai_ready": False, "meetings_ready": False}


def test_internal_notes_stay_out_of_the_activity_log_reports_and_downloads(
    app: FastAPI, db: Session, settings: Settings
) -> None:
    desk = set_up(app, db)
    talk(desk)
    day = iso(today(settings))
    ok(desk.agent_api.post("/issues/IT-1/time-logs", json={"hours": 1, "log_date": day}), 201)

    # The agent sees both; the requester sees only the reply.
    staff_view = json.dumps(ok(desk.agent_api.get("/issues/IT-1/comments")))
    assert SECRET in staff_view and PUBLIC in staff_view
    portal_view = json.dumps(ok(desk.requester_api.get("/portal/tickets/IT-1")))
    assert PUBLIC in portal_view and SECRET not in portal_view
    notices = json.dumps(ok(desk.requester_api.get("/notifications")))
    assert SECRET not in notices

    # The activity log says a comment was made, never what it said: on screen and in files.
    log = ok(desk.boss_api.get("/admin/activity"))
    assert [e["what"] for e in log["entries"]].count("Commented") == 2
    assert SECRET not in json.dumps(log) and PUBLIC not in json.dumps(log)
    as_csv = desk.boss_api.get("/admin/activity.csv")
    assert as_csv.status_code == 200 and "Commented" in as_csv.text
    assert SECRET not in as_csv.text
    as_xlsx = desk.boss_api.get("/admin/activity.xlsx")
    assert as_xlsx.status_code == 200
    with zipfile.ZipFile(io.BytesIO(as_xlsx.content)) as book:
        sheets = "".join(book.read(name).decode("utf-8") for name in book.namelist())
    assert "Commented" in sheets and SECRET not in sheets

    # Reports and exports carry tasks, people and hours, not the conversation.
    for path in (
        "/reports/projects",
        "/reports/projects.csv",
        "/reports/time",
        "/reports/time.csv",
        "/projects/IT/reports/status",
        "/projects/IT/reports/status.csv",
        "/projects/IT/export.csv",
        "/admin/export.csv",
        "/projects/IT/stats",
        "/support/overview",
        "/support/sla-report",
        "/support/desks",
        "/support/client-tickets?client_id=none",
        f"/support/time-report?from={day}&to={day}",
    ):
        response = desk.boss_api.get(path)
        assert response.status_code == 200, f"{path}: {response.text}"
        assert SECRET not in response.text, path


def test_ai_drafts_on_a_ticket_do_not_send_the_conversation(
    app: FastAPI, db: Session, monkeypatch: pytest.MonkeyPatch
) -> None:
    desk = set_up(app, db)
    talk(desk)
    sent: list[str] = []

    def provider(request: httpx2.Request) -> httpx2.Response:
        sent.append(request.content.decode("utf-8"))
        reply = {
            "choices": [{"message": {"content": "## Goal\nFix it."}, "finish_reason": "stop"}],
            "usage": {"prompt_tokens": 10, "completion_tokens": 5},
        }
        return httpx2.Response(200, json=reply)

    monkeypatch.setattr(http, "TRANSPORT", httpx2.MockTransport(provider))
    service = {"provider": "xai", "model": "grok", "api_key": "sk-ai-key-5678"}
    ok(desk.boss_api.put("/admin/integrations/ai", json=service))
    # The agent has no AI access until an admin gives it.
    assert desk.agent_api.post("/issues/IT-1/ai/description").status_code == 403
    ok(desk.boss_api.patch(f"/admin/users/{desk.agent.id}", json={"ai_access": True}))

    drafted = ok(signed_in(app, desk.agent).post("/issues/IT-1/ai/description"))
    assert drafted == {"text": "## Goal\nFix it."}
    assert len(sent) == 1
    assert "Screen flickers" in sent[0]  # the ticket's title is what the draft is about
    assert SECRET not in sent[0] and PUBLIC not in sent[0]


def test_requester_accounts_cannot_have_ai_access(app: FastAPI, db: Session) -> None:
    desk = set_up(app, db)
    refused = desk.boss_api.patch(f"/admin/users/{desk.requester.id}", json={"ai_access": True})
    assert refused.status_code == 422 and first_field(refused) == "ai_access"
    both = desk.boss_api.patch(
        f"/admin/users/{desk.agent.id}", json={"account_type": "requester", "ai_access": True}
    )
    assert both.status_code == 422 and first_field(both) == "ai_access"

    # Staff with AI access who become requesters lose it, and the audit trail says so.
    ok(desk.boss_api.patch(f"/admin/users/{desk.agent.id}", json={"ai_access": True}))
    changed = ok(
        desk.boss_api.patch(f"/admin/users/{desk.agent.id}", json={"account_type": "requester"})
    )
    assert changed["account_type"] == "requester" and changed["ai_access"] is False
    actions = [
        e.action
        for e in db.scalars(select(AuditEvent).where(AuditEvent.target_id == desk.agent.id))
    ]
    assert actions.count("user.ai_access_granted") == 1
    assert actions.count("user.ai_access_removed") == 1
    assert "user.account_type_changed" in actions
    # Making them staff again does not bring it back.
    again = ok(desk.boss_api.patch(f"/admin/users/{desk.agent.id}", json={"account_type": "staff"}))
    assert again["ai_access"] is False
    ok(desk.boss_api.patch(f"/admin/users/{desk.agent.id}", json={"ai_access": True}))


def test_rejected_time_is_left_out_of_ticket_hours_and_the_support_time_report(
    app: FastAPI, db: Session, settings: Settings
) -> None:
    desk = set_up(app, db)
    raise_ticket(desk.requester_api, desk.type_id)
    day = iso(today(settings))
    kept = ok(
        desk.agent_api.post("/issues/IT-1/time-logs", json={"hours": 1.5, "log_date": day}), 201
    )
    wrong = ok(
        desk.agent_api.post("/issues/IT-1/time-logs", json={"hours": 4, "log_date": day}), 201
    )
    report = f"/support/time-report?from={day}&to={day}"
    assert ok(desk.agent_api.get("/issues/IT-1"))["ticket"]["logged_hours"] == 5.5
    assert ok(desk.boss_api.get(report))["totals"]["support_hours"] == 5.5

    ok(desk.admin_api.post(f"/projects/IT/time-logs/{wrong['id']}/reject"))
    assert ok(desk.agent_api.get("/issues/IT-1"))["ticket"]["logged_hours"] == 1.5
    queue = ok(desk.agent_api.get("/projects/IT/queue"))
    assert queue["items"][0]["ticket"]["logged_hours"] == 1.5
    totals = ok(desk.boss_api.get(report))["totals"]
    assert totals == {"support_hours": 1.5, "implementation_hours": 0.0, "total_hours": 1.5}
    # Approved time counts like time nobody has looked at yet.
    ok(desk.admin_api.post(f"/projects/IT/time-logs/{kept['id']}/approve"))
    assert ok(desk.agent_api.get("/issues/IT-1"))["ticket"]["logged_hours"] == 1.5
    assert ok(desk.boss_api.get(report))["totals"]["support_hours"] == 1.5


def test_time_logged_with_a_time_of_day_counts_on_the_ticket_and_in_both_time_reports(
    app: FastAPI, db: Session, settings: Settings
) -> None:
    desk = set_up(app, db)
    acme = make_client(db, "Acme")
    raise_ticket(desk.requester_api, desk.type_id)
    ok(desk.agent_api.patch("/issues/IT-1/ticket", json={"client_id": str(acme.id)}))
    day = iso(today(settings))
    # Hours worked out from the times, as the ticket panel's quick form sends them.
    timed: dict[str, Any] = {
        "hours": None,
        "log_date": day,
        "start_time": "09:15",
        "end_time": "10:45",
        "note": "On the phone with Asha",
    }
    log = ok(desk.agent_api.post("/issues/IT-1/time-logs", json=timed), 201)
    assert log["hours"] == 1.5 and log["start_time"] == "09:15"
    ok(desk.agent_api.post("/issues/IT-1/time-logs", json={"hours": 0.5, "log_date": day}), 201)

    assert ok(desk.agent_api.get("/issues/IT-1"))["ticket"]["logged_hours"] == 2.0
    support = ok(desk.boss_api.get(f"/support/time-report?from={day}&to={day}"))
    assert support["totals"] == {
        "support_hours": 2.0,
        "implementation_hours": 0.0,
        "total_hours": 2.0,
    }
    assert [(r["client"]["name"], r["kind"], r["hours"]) for r in support["rows"]] == [
        ("Acme", "support", 2.0)
    ]

    # The Reports area's time report is its own page at its own address, and agrees.
    reports = ok(desk.boss_api.get(f"/reports/time?start_date={day}&end_date={day}"))
    assert "tables" in reports and "totals" not in reports
    people = next(t for t in reports["tables"] if t["id"] == "people")
    assert {row["person"]: row["logged"] for row in people["rows"]} == {"Agent Smith": 2.0}
    entries = next(t for t in reports["tables"] if t["id"] == "entries")
    assert sorted(row["hours"] for row in entries["rows"]) == [0.5, 1.5]
    assert any("09:15" in str(row["work_time"]) for row in entries["rows"])


def test_the_activity_log_names_ticket_changes(app: FastAPI, db: Session) -> None:
    desk = set_up(app, db)
    acme = make_client(db, "Acme")
    raise_ticket(desk.requester_api, desk.type_id)
    ok(desk.agent_api.patch("/issues/IT-1/ticket", json={"client_id": str(acme.id), "level": "L2"}))
    ok(desk.requester_api.post("/portal/tickets/IT-1/resolve"))
    ok(desk.requester_api.put("/portal/tickets/IT-1/rating", json={"satisfaction": 4}))

    entries = ok(desk.boss_api.get("/admin/activity", params={"project": "IT"}))["entries"]
    whats = [e["what"] for e in entries]
    assert "Changed the client from none to Acme" in whats
    assert "Changed the support level from L1 to L2" in whats
    assert "Changed the satisfaction rating from none to 4" in whats
    # What the requester did in the portal is in the log under their name.
    by_requester = {
        e["what"] for e in entries if e["actor"] and e["actor"]["id"] == str(desk.requester.id)
    }
    assert "Created the item" in by_requester
    history = ok(desk.agent_api.get("/issues/IT-1/history"))
    assert {"client", "level", "satisfaction"} <= {e["field"] for e in history}


def test_calendar_reminders_go_to_the_team_and_never_to_requesters(
    app: FastAPI, db: Session, settings: Settings
) -> None:
    desk = set_up(app, db)
    raise_ticket(desk.requester_api, desk.type_id)
    # A requester can't be put on the project, so nothing on its calendar reaches them.
    added = desk.admin_api.put(f"/projects/IT/members/{desk.requester.id}", json={"role": "member"})
    assert added.status_code == 422
    reminder = ok(
        desk.agent_api.post(
            "/projects/IT/events",
            json={
                "kind": "reminder",
                "title": "Patch the print server",
                "on_date": iso(utcnow().date() + timedelta(days=1)),
            },
        ),
        201,
    )
    row = db.get(CalendarEvent, reminder["id"])
    assert row is not None
    row.remind_at = utcnow() - timedelta(minutes=1)
    db.commit()
    members = set(
        db.scalars(select(ProjectMember.user_id).where(ProjectMember.project_id == desk.project.id))
    )
    assert send_reminders(db, settings) == {"reminders": 1, "notifications": len(members)}
    reminded = set(
        db.scalars(select(Notification.user_id).where(Notification.kind == "calendar_reminder"))
    )
    assert reminded == members and desk.requester.id not in reminded
    kinds = {n["kind"] for n in ok(desk.requester_api.get("/notifications"))["items"]}
    assert "calendar_reminder" not in kinds


def test_requesters_stay_out_of_staff_pickers_and_reports(app: FastAPI, db: Session) -> None:
    desk = set_up(app, db)
    raise_ticket(desk.requester_api, desk.type_id)
    other = make_project(db, "APP", {desk.agent: "member"})
    assert other.key == "APP"
    # The requester raised IT-1, so they are its reporter, but no report or picker lists them
    # as one of the team.
    members = ok(desk.agent_api.get("/projects/IT/members"))
    assert str(desk.requester.id) not in json.dumps(members)
    for path in ("/reports/time", "/reports/projects", "/projects/IT/reports/status"):
        text = desk.boss_api.get(path).text
        assert "Asha Asker" not in text, path
    assert db.get(User, desk.requester.id) is not None
