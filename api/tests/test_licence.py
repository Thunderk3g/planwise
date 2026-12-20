"""The licence fixed in app.licence: read-only outside its dates, and at most MAX_USERS people."""

from __future__ import annotations

from datetime import date, timedelta

import pytest
from fastapi import FastAPI
from sqlalchemy.orm import Session

from app import licence
from app.models import Invite
from app.services.common import utcnow
from tests.helpers import PASSWORD, Api, error_code, make_project, make_user, signed_in


def on(monkeypatch: pytest.MonkeyPatch, day: date) -> None:
    monkeypatch.setattr(licence, "today", lambda tz: day)


def test_the_licence_is_hard_coded() -> None:
    assert date(2026, 1, 1) == licence.LICENCE_START
    assert date(2027, 1, 1) == licence.LICENCE_END
    assert licence.MAX_USERS == 40


@pytest.mark.parametrize("day", [date(2026, 1, 1), date(2026, 12, 31)])
def test_changes_are_allowed_inside_the_period(
    app: FastAPI, db: Session, monkeypatch: pytest.MonkeyPatch, day: date
) -> None:
    on(monkeypatch, day)
    api = signed_in(app, make_user(db, "admin@example.com", is_admin=True))
    assert api.post("/projects", json={"key": "MKT", "name": "Marketing"}).status_code == 201


@pytest.mark.parametrize("day", [date(2027, 1, 1), date(2027, 6, 1), date(2025, 12, 31)])
def test_planwise_is_read_only_outside_the_period(
    app: FastAPI, db: Session, monkeypatch: pytest.MonkeyPatch, day: date
) -> None:
    admin = make_user(db, "admin@example.com", is_admin=True)
    make_project(db, "MKT")
    on(monkeypatch, day)
    api = signed_in(app, admin)  # signing in still works

    refused = api.post("/projects", json={"key": "OPS", "name": "Operations"})
    assert refused.status_code == 403
    assert error_code(refused) == "licence_ended"
    assert "read-only" in refused.json()["error"]["message"]
    for method, path in [
        ("POST", "/projects/MKT/issues"),
        ("PATCH", "/projects/MKT"),
        ("DELETE", "/projects/MKT"),
        ("POST", "/admin/invites"),
    ]:
        assert error_code(api.request(method, path, json={})) == "licence_ended", (method, path)

    # Reading and exporting still work, and people can still get in and out.
    assert api.get("/projects").status_code == 200
    assert api.get("/home").status_code == 200
    me = api.get("/auth/me").json()
    assert me["licence"]["expired"] is True
    assert me["licence"]["end"] == "2027-01-01"
    assert api.post("/notifications/read-all").status_code != 403
    status = api.get("/admin/status").json()
    check = next(c for c in status["checks"] if c["key"] == "licence")
    assert check["level"] == "critical"
    assert "read-only" in check["summary"]
    assert api.post("/auth/logout").status_code == 204


def test_admins_are_warned_in_the_last_30_days(
    app: FastAPI, db: Session, monkeypatch: pytest.MonkeyPatch
) -> None:
    on(monkeypatch, date(2026, 12, 20))
    api = signed_in(app, make_user(db, "admin@example.com", is_admin=True))
    info = api.get("/auth/me").json()["licence"]
    assert info["ending_soon"] is True and info["days_left"] == 12
    check = next(c for c in api.get("/admin/status").json()["checks"] if c["key"] == "licence")
    assert check["level"] == "warn"
    assert "1 Jan 2027, in 12 days" in check["summary"]


def fill(db: Session, count: int) -> None:
    for n in range(count):
        make_user(db, f"person{n}@example.com")


def test_invites_stop_at_40_people(app: FastAPI, db: Session) -> None:
    admin = make_user(db, "admin@example.com", is_admin=True)
    fill(db, licence.MAX_USERS - 2)  # 39 accounts with the admin
    api = signed_in(app, admin)
    assert api.post("/admin/invites", json={"email": "last@example.com"}).status_code == 201
    # The open invite holds the 40th place.
    full = api.post("/admin/invites", json={"email": "one.more@example.com"})
    assert full.status_code == 409
    assert error_code(full) == "user_limit"
    assert "40 people" in full.json()["error"]["message"]
    assert api.get("/auth/me").json()["licence"]["places_left"] == 0

    # Cancelling the invite frees the place again.
    invite = db.query(Invite).filter_by(email="last@example.com").one()
    assert api.delete(f"/admin/invites/{invite.id}").status_code == 204
    assert api.post("/admin/invites", json={"email": "one.more@example.com"}).status_code == 201


def test_an_old_invite_cannot_make_a_41st_account(app: FastAPI, db: Session) -> None:
    admin = make_user(db, "admin@example.com", is_admin=True)
    api = signed_in(app, admin)
    token = api.post("/admin/invites", json={"email": "late@example.com"}).json()["link"]
    token = token.split("#token=")[1]
    fill(db, licence.MAX_USERS - 1)  # accounts made some other way fill every place
    accepted = Api(app).client.post(
        "/api/v1/auth/invites/accept",
        json={"token": token, "display_name": "Late", "password": PASSWORD},
    )
    assert accepted.status_code == 409
    assert error_code(accepted) == "user_limit"


def test_reactivating_someone_needs_a_free_place(app: FastAPI, db: Session) -> None:
    admin = make_user(db, "admin@example.com", is_admin=True)
    gone = make_user(db, "gone@example.com")
    api = signed_in(app, admin)
    assert api.patch(f"/admin/users/{gone.id}", json={"is_active": False}).status_code == 200
    fill(db, licence.MAX_USERS - 1)
    refused = api.patch(f"/admin/users/{gone.id}", json={"is_active": True})
    assert refused.status_code == 409
    assert error_code(refused) == "user_limit"
    # Deactivating someone else frees a place.
    other = db.query(type(gone)).filter_by(email="person0@example.com").one()
    assert api.patch(f"/admin/users/{other.id}", json={"is_active": False}).status_code == 200
    assert api.patch(f"/admin/users/{gone.id}", json={"is_active": True}).status_code == 200


def test_expired_invites_do_not_hold_a_place(db: Session) -> None:
    make_user(db, "admin@example.com", is_admin=True)
    db.add(
        Invite(email="old@example.com", token_hash=b"x" * 32, expires_at=utcnow() - timedelta(1))
    )
    db.commit()
    assert licence.open_invites(db) == 0
    assert licence.active_users(db) == 1


def test_portal_requesters_do_not_take_a_place(app: FastAPI, db: Session) -> None:
    admin = make_user(db, "admin@example.com", is_admin=True)
    fill(db, licence.MAX_USERS - 1)  # every staff place is taken
    for n in range(5):
        make_user(db, f"customer{n}@example.com", account_type="requester")
    assert licence.active_users(db) == licence.MAX_USERS
    api = signed_in(app, admin)
    staff = api.post("/admin/invites", json={"email": "staff@example.com"})
    assert error_code(staff) == "user_limit"
    portal = api.post(
        "/admin/invites", json={"email": "customer@example.com", "account_type": "requester"}
    )
    assert portal.status_code == 201, portal.text
    # Turning a requester into staff needs a place too.
    customer = db.query(type(admin)).filter_by(email="customer0@example.com").one()
    promoted = api.patch(f"/admin/users/{customer.id}", json={"account_type": "staff"})
    assert error_code(promoted) == "user_limit"
