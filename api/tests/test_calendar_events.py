"""F-03: shared events and reminders on the project calendar."""

from __future__ import annotations

from datetime import date, timedelta

from fastapi import FastAPI
from sqlalchemy import select
from sqlalchemy.orm import Session

from app.config import Settings
from app.models import CalendarEvent, Notification
from app.services.calendar_events import send_reminders
from app.services.common import utcnow
from tests.helpers import make_project, make_user, signed_in


def test_members_share_events_and_only_the_author_or_an_admin_changes_them(
    app: FastAPI, db: Session
) -> None:
    lead = make_user(db, "lead@example.com", "Asha Lead")
    member = make_user(db, "member@example.com", "Bikash Member")
    other = make_user(db, "other@example.com", "Chandra Member")
    viewer = make_user(db, "viewer@example.com", "Dipa Viewer")
    outsider = make_user(db, "out@example.com", "Oscar Outsider")
    make_project(db, "MKT", {lead: "admin", member: "member", other: "member", viewer: "viewer"})
    bikash, chandra, asha = signed_in(app, member), signed_in(app, other), signed_in(app, lead)

    day = date.today() + timedelta(days=3)
    created = bikash.post(
        "/projects/MKT/events",
        json={
            "title": "  Client  review ",
            "on_date": str(day),
            "at_time": "14:30",
            "end_time": "15:30",
            "note": "Room 2",
        },
    )
    assert created.status_code == 201, created.text
    event = created.json()
    assert event["title"] == "Client review"
    assert event["kind"] == "event" and event["remind_at"] is None
    assert event["at_time"] == "14:30" and event["end_time"] == "15:30"
    backwards = {"title": "x", "on_date": str(day), "at_time": "10:00", "end_time": "09:00"}
    assert bikash.post("/projects/MKT/events", json=backwards).status_code == 422

    # Everyone in the project sees it; people outside don't.
    window = {"from": str(day - timedelta(days=1)), "to": str(day + timedelta(days=1))}
    for api in (chandra, signed_in(app, viewer), asha):
        listed = api.get("/calendar/events", params={**window, "project": "MKT"}).json()
        assert [e["title"] for e in listed] == ["Client review"]
    assert signed_in(app, outsider).get("/calendar/events", params=window).json() == []
    # Only members: a global admin outside the project doesn't see it either.
    boss = make_user(db, "boss@example.com", "Sita Admin", is_admin=True)
    assert signed_in(app, boss).get("/calendar/events", params=window).json() == []
    seen = {e["id"]: e for e in chandra.get("/calendar/events", params=window).json()}
    assert seen[event["id"]]["can_edit"] is False
    assert bikash.get("/calendar/events", params=window).json()[0]["can_edit"] is True

    # Viewers can't add; another member can't change it; the author and admins can.
    viewer_api = signed_in(app, viewer)
    assert (
        viewer_api.post(
            "/projects/MKT/events", json={"title": "x", "on_date": str(day)}
        ).status_code
        == 403
    )
    path = f"/projects/MKT/events/{event['id']}"
    assert chandra.patch(path, json={"title": "Mine now"}).status_code == 403
    assert chandra.delete(path).status_code == 403
    moved = bikash.patch(path, json={"on_date": str(day + timedelta(days=1)), "at_time": None})
    assert moved.json()["at_time"] is None
    assert moved.json()["end_time"] is None  # all day again
    assert asha.patch(path, json={"note": "Room 3"}).json()["note"] == "Room 3"
    assert (
        bikash.post("/projects/MKT/events", json={"title": " ", "on_date": str(day)}).status_code
        == 422
    )
    assert (
        bikash.get(
            "/calendar/events", params={"from": "2026-01-01", "to": "2026-06-01"}
        ).status_code
        == 422
    )
    assert asha.delete(path).status_code == 204
    assert bikash.get("/calendar/events", params=window).json() == []


def test_reminders_reach_every_member_once_at_their_time(
    app: FastAPI, db: Session, settings: Settings
) -> None:
    lead = make_user(db, "lead@example.com", "Asha Lead")
    member = make_user(db, "member@example.com", "Bikash Member")
    make_project(db, "MKT", {lead: "admin", member: "member"})
    asha = signed_in(app, lead)

    later = asha.post(
        "/projects/MKT/events",
        json={
            "kind": "reminder",
            "title": "Send invoices",
            "on_date": str(date.today() + timedelta(days=5)),
        },
    ).json()
    assert later["remind_at"] is not None and later["reminded"] is False
    # A reminder set for a time already past is not sent.
    past = asha.post(
        "/projects/MKT/events",
        json={"kind": "reminder", "title": "Old", "on_date": str(date.today() - timedelta(days=2))},
    ).json()
    assert past["reminded"] is True

    assert send_reminders(db, settings)["reminders"] == 0
    # Its time comes.
    row = db.scalar(select(CalendarEvent).where(CalendarEvent.title == "Send invoices"))
    assert row is not None
    row.remind_at = utcnow() - timedelta(minutes=1)
    db.commit()
    result = send_reminders(db, settings)
    assert result == {"reminders": 1, "notifications": 2}  # the author is reminded too
    assert send_reminders(db, settings)["reminders"] == 0

    bell = signed_in(app, member).get("/notifications").json()
    items = bell["items"] if isinstance(bell, dict) else bell
    reminder = next(n for n in items if n["kind"] == "calendar_reminder")
    assert reminder["text"].startswith("Reminder: Send invoices (")
    assert reminder["link"] == "/p/MKT/calendar"
    assert db.scalar(select(Notification).where(Notification.user_id == lead.id)) is not None
