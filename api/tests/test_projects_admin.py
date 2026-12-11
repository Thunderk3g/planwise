"""Projects, members, the user directory, preferences, admin screens and the audit trail."""

from __future__ import annotations

import psycopg
import pytest
from fastapi import FastAPI
from sqlalchemy import select, text
from sqlalchemy.orm import Session

from app.models import AuditEvent, Status
from tests.conftest import APP_PASSWORD, role_conninfo
from tests.helpers import make_project, make_user, signed_in


def test_creating_a_project_adds_default_statuses_and_the_creator(
    app: FastAPI, db: Session
) -> None:
    admin = make_user(db, "admin@example.com", is_admin=True)
    api = signed_in(app, admin)
    response = api.post(
        "/projects", json={"key": "mkt", "name": " Marketing ", "description": "Ads"}
    )
    assert response.status_code == 201, response.text
    body = response.json()
    assert body["key"] == "MKT" and body["name"] == "Marketing"
    names = db.scalars(select(Status.name).order_by(Status.position)).all()
    assert names == ["To Do", "In Progress", "Done"]
    members = api.get("/projects/MKT/members").json()
    assert members[0]["user"]["email"] == "admin@example.com" and members[0]["role"] == "admin"


@pytest.mark.parametrize("key", ["M", "1AB", "TOOLONGKEY1", "MK-T", "mk t"])
def test_bad_project_keys_are_refused(app: FastAPI, db: Session, key: str) -> None:
    api = signed_in(app, make_user(db, "admin@example.com", is_admin=True))
    response = api.post("/projects", json={"key": key, "name": "X"})
    assert response.status_code == 422


def test_duplicate_keys_are_refused(app: FastAPI, db: Session) -> None:
    api = signed_in(app, make_user(db, "admin@example.com", is_admin=True))
    assert api.post("/projects", json={"key": "OPS", "name": "Ops"}).status_code == 201
    assert api.post("/projects", json={"key": "ops", "name": "Ops 2"}).status_code == 409


def test_project_admins_manage_members(app: FastAPI, db: Session) -> None:
    lead = make_user(db, "lead@example.com")
    other = make_user(db, "other@example.com")
    make_project(db, "OPS", {lead: "admin"})
    api = signed_in(app, lead)
    assert api.put(f"/projects/OPS/members/{other.id}", json={"role": "viewer"}).status_code == 200
    assert api.put(f"/projects/OPS/members/{other.id}", json={"role": "member"}).status_code == 200
    roles = {m["user"]["email"]: m["role"] for m in api.get("/projects/OPS/members").json()}
    assert roles["other@example.com"] == "member"
    assert api.delete(f"/projects/OPS/members/{other.id}").status_code == 204
    assert signed_in(app, other).get("/projects/OPS").status_code == 404
    actions = set(db.scalars(select(AuditEvent.action)))
    assert {"member.added", "member.role_changed", "member.removed"} <= actions


def test_project_settings_update(app: FastAPI, db: Session) -> None:
    lead = make_user(db, "lead@example.com")
    make_project(db, "OPS", {lead: "admin"})
    api = signed_in(app, lead)
    response = api.patch(
        "/projects/OPS", json={"sprints_enabled": True, "done_window_days": 7, "description": "x"}
    )
    assert response.status_code == 200
    assert response.json()["sprints_enabled"] is True and response.json()["done_window_days"] == 7
    assert api.patch("/projects/OPS", json={"done_window_days": 0}).status_code == 422


def test_directory_and_preferences(app: FastAPI, db: Session) -> None:
    user = make_user(db, "asha@example.com", "Asha Rai")
    make_user(db, "bikash@example.com", "Bikash")
    api = signed_in(app, user)
    found = api.get("/users", params={"q": "rai"}).json()
    assert [u["display_name"] for u in found] == ["Asha Rai"]
    assert api.get("/me/preferences").json()["email_mode"] == "immediate"
    updated = api.put(
        "/me/preferences", json={"email_mode": "daily", "mentions_immediately": False}
    )
    assert updated.json() == {"email_mode": "daily", "mentions_immediately": False}


def test_directory_pages_through_everyone(app: FastAPI, db: Session) -> None:
    """People after the first page can be reached, and the total says how many there are."""
    me = make_user(db, "zed@example.com", "Zed Last")
    for n in range(60):
        make_user(db, f"person{n:02d}@example.com", f"Person {n:02d}")
    make_user(db, "gone@example.com", "Aaa Gone").is_active = False
    db.commit()
    api = signed_in(app, me)

    first = api.get("/users")
    assert first.headers["x-total-count"] == "61"  # active people only
    assert len(first.json()) == 50 and first.json()[0]["display_name"] == "Person 00"
    assert set(first.json()[0]) == {"id", "display_name", "email"}

    rest = api.get("/users", params={"offset": 50})
    assert rest.headers["x-total-count"] == "61"
    assert [u["display_name"] for u in rest.json()][-1] == "Zed Last" and len(rest.json()) == 11
    assert not {u["id"] for u in first.json()} & {u["id"] for u in rest.json()}

    everyone = api.get("/users", params={"limit": 200})
    assert len(everyone.json()) == 61
    assert api.get("/users", params={"offset": 61}).json() == []

    found = api.get("/users", params={"q": "person 1", "limit": 3})
    assert found.headers["x-total-count"] == "10" and len(found.json()) == 3
    assert api.get("/users", params={"q": "  "}).headers["x-total-count"] == "61"

    for bad in ({"limit": 0}, {"limit": 201}, {"offset": -1}):
        assert api.get("/users", params=bad).status_code == 422


def test_status_page_has_five_checks(app: FastAPI, db: Session) -> None:
    admin = make_user(db, "admin@example.com", is_admin=True)
    body = signed_in(app, admin).get("/admin/status").json()
    assert [c["key"] for c in body["checks"]] == ["backups", "worker", "disk", "email", "tls"]
    for check in body["checks"]:
        assert check["level"] in ("ok", "warn", "critical")
        assert "docs/ops.md" in check["fix"]
    assert body["level"] in ("warn", "critical")  # no backup has run in the test database


def test_status_page_reads_backup_and_worker_runs(app: FastAPI, db: Session) -> None:
    admin = make_user(db, "admin@example.com", is_admin=True)
    db.execute(
        text(
            "INSERT INTO job_runs (job, period_key, status, finished_at, detail) VALUES "
            "('backup', '2026-12-01', 'ok', now(), "
            """'{"offsite": "uploaded", "tls": {"not_after": "Dec  1 00:00:00 2099 GMT"}}'),"""
            "('worker', 'heartbeat', 'ok', now(), '{}')"
        )
    )
    db.commit()
    checks = {c["key"]: c for c in signed_in(app, admin).get("/admin/status").json()["checks"]}
    assert checks["backups"]["level"] == "ok"
    assert checks["worker"]["level"] == "ok"
    assert checks["tls"]["level"] == "ok"


def test_test_email_needs_smtp(app: FastAPI, db: Session) -> None:
    admin = make_user(db, "admin@example.com", is_admin=True)
    response = signed_in(app, admin).post("/admin/status/test-email")
    assert response.status_code == 409


def test_audit_log_lists_admin_actions(app: FastAPI, db: Session) -> None:
    admin = make_user(db, "admin@example.com", is_admin=True)
    api = signed_in(app, admin)
    api.post("/projects", json={"key": "OPS", "name": "Ops"})
    entries = api.get("/admin/audit").json()
    assert entries[0]["action"] == "project.created"
    assert entries[0]["actor"] == admin.display_name


def test_history_and_audit_are_append_only_for_the_app_role(db: Session) -> None:
    admin = make_user(db, "admin@example.com", is_admin=True)
    make_project(db, "OPS")
    db.add(AuditEvent(actor_id=admin.id, action="x"))
    db.commit()
    with psycopg.connect(role_conninfo("planwise_app", APP_PASSWORD), autocommit=True) as conn:
        for statement in (
            "UPDATE audit_events SET action = 'y'",
            "DELETE FROM audit_events",
            "DELETE FROM issue_events",
            "TRUNCATE users CASCADE",
        ):
            with pytest.raises(psycopg.errors.InsufficientPrivilege):
                conn.execute(statement)  # type: ignore[arg-type]
