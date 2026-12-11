"""Sprints, the project dashboard, CSV export and adoption (Phase 6)."""

from __future__ import annotations

import csv
import io

import pytest
from fastapi import FastAPI
from sqlalchemy import event, select, text
from sqlalchemy.orm import Session

from app.models import AuditEvent
from app.services.reports import safe_cell
from tests.helpers import Api, make_project, make_user, signed_in


@pytest.fixture
def lead(app: FastAPI, db: Session) -> Api:
    user = make_user(db, "lead@example.com", "Lena")
    make_project(db, "MKT", {user: "admin"})
    api = signed_in(app, user)
    api.patch("/projects/MKT", json={"sprints_enabled": True, "story_points_enabled": True})
    return api


def _issue(api: Api, title: str, **fields: object) -> dict:
    return api.post("/projects/MKT/issues", json={"title": title, **fields}).json()


def test_sprint_lifecycle_and_carry_over(lead: Api) -> None:
    first = lead.post(
        "/projects/MKT/sprints",
        json={"name": "Sprint 1", "start_date": "2026-12-01", "end_date": "2026-12-14"},
    ).json()
    second = lead.post("/projects/MKT/sprints", json={"name": "Sprint 2"}).json()
    assert (
        lead.post(
            "/projects/MKT/sprints",
            json={"name": "Bad", "start_date": "2026-12-10", "end_date": "2026-12-01"},
        ).status_code
        == 422
    )
    done_status = next(
        s["id"] for s in lead.get("/projects/MKT/statuses").json() if s["name"] == "Done"
    )
    finished = _issue(lead, "Finished", sprint_id=first["id"], story_points=3)
    unfinished = _issue(lead, "Unfinished", sprint_id=first["id"], story_points=5)
    lead.patch(f"/issues/{finished['key']}", json={"status_id": done_status})

    assert lead.post(f"/projects/MKT/sprints/{first['id']}/start").json()["state"] == "active"
    assert lead.post(f"/projects/MKT/sprints/{second['id']}/start").status_code == 409  # one active
    board = lead.get("/projects/MKT/board").json()
    assert board["sprint"]["name"] == "Sprint 1"
    assert lead.patch("/projects/MKT", json={"sprints_enabled": False}).status_code == 409
    assert lead.delete(f"/projects/MKT/sprints/{first['id']}").status_code == 409

    listed = {s["name"]: s for s in lead.get("/projects/MKT/sprints").json()}
    assert listed["Sprint 1"]["issue_count"] == 2 and listed["Sprint 1"]["done_count"] == 1
    assert listed["Sprint 1"]["points"] == 8

    done = lead.post(
        f"/projects/MKT/sprints/{first['id']}/complete", json={"carry_to": second["id"]}
    )
    assert done.json()["state"] == "completed" and done.json()["carried_over"] == 1
    assert lead.get(f"/issues/{unfinished['key']}").json()["sprint_id"] == second["id"]
    assert lead.get(f"/issues/{finished['key']}").json()["sprint_id"] == first["id"]
    history = lead.get(f"/issues/{unfinished['key']}/history").json()
    assert history[-1]["kind"] == "sprint_carried_over" and history[-1]["new"]["name"] == "Sprint 2"
    assert lead.patch(f"/projects/MKT/sprints/{first['id']}", json={"name": "x"}).status_code == 409
    # A completed sprint can't take new items.
    assert (
        lead.patch(f"/issues/{unfinished['key']}", json={"sprint_id": first["id"]}).status_code
        == 422
    )
    assert lead.delete(f"/projects/MKT/sprints/{second['id']}").status_code == 204
    assert lead.get(f"/issues/{unfinished['key']}").json()["sprint_id"] is None


def test_sprint_actions_use_the_state_as_it_is_under_the_lock(
    lead: Api, db: Session, monkeypatch: pytest.MonkeyPatch
) -> None:
    """Someone else finishes first while this request waits for the project lock."""
    from app.services import sprints as service

    first = lead.post("/projects/MKT/sprints", json={"name": "Sprint 1"}).json()
    second = lead.post("/projects/MKT/sprints", json={"name": "Sprint 2"}).json()
    assert lead.post(f"/projects/MKT/sprints/{first['id']}/start").status_code == 200
    real_lock = service.lock_project
    meanwhile: list[str] = []

    def lock_after_someone_else(session: Session, project_id: object) -> object:
        if meanwhile:
            db.execute(text(meanwhile.pop()))
            db.commit()
        return real_lock(session, project_id)  # type: ignore[arg-type]

    monkeypatch.setattr(service, "lock_project", lock_after_someone_else)
    meanwhile.append(
        f"UPDATE sprints SET state = 'completed', completed_at = now() WHERE id = '{first['id']}'"
    )
    assert lead.post(f"/projects/MKT/sprints/{first['id']}/complete", json={}).status_code == 409
    meanwhile.append(
        f"UPDATE sprints SET state = 'active', started_at = now() WHERE id = '{second['id']}'"
    )
    assert lead.delete(f"/projects/MKT/sprints/{second['id']}").status_code == 409
    meanwhile.append(f"DELETE FROM sprints WHERE id = '{second['id']}'")
    assert lead.post(f"/projects/MKT/sprints/{second['id']}/complete", json={}).status_code == 404


def test_sprints_need_the_switch(app: FastAPI, db: Session) -> None:
    user = make_user(db, "lead@example.com")
    make_project(db, "OPS", {user: "admin"})
    assert signed_in(app, user).post("/projects/OPS/sprints", json={"name": "S"}).status_code == 409


def test_dashboard_counts(lead: Api) -> None:
    me = lead.user["id"]  # type: ignore[index]
    _issue(lead, "Late", assignee_id=me, due_date="2020-01-01")
    _issue(lead, "Open")
    stats = lead.get("/projects/MKT/stats").json()
    assert {s["name"]: s["count"] for s in stats["by_status"]}["To Do"] == 2
    assert stats["open"] == 2 and stats["created_last_7_days"] == 2
    assert [i["title"] for i in stats["overdue"]] == ["Late"]
    assert sorted(
        (a["user"] or {}).get("display_name", "Unassigned") for a in stats["by_assignee"]
    ) == ["Lena", "Unassigned"]


def test_csv_export_is_safe_and_audited(lead: Api, db: Session) -> None:
    _issue(lead, '=HYPERLINK("http://evil")', description_md="नमस्ते")
    _issue(lead, "Normal, with comma")
    response = lead.get("/projects/MKT/export.csv")
    assert response.status_code == 200
    assert response.headers["content-disposition"].startswith("attachment;")
    text = response.content.decode("utf-8")
    assert text.startswith("\ufeff")
    rows = list(csv.reader(io.StringIO(text.lstrip("\ufeff"))))
    assert rows[0][:4] == ["key", "project", "type", "title"]
    titles = {row[3] for row in rows[1:]}
    assert '\'=HYPERLINK("http://evil")' in titles and "Normal, with comma" in titles
    assert "नमस्ते" in text
    assert "export.csv" in set(db.scalars(select(AuditEvent.action)))
    assert safe_cell("-1") == "'-1" and safe_cell("@x") == "'@x" and safe_cell(5) == "5"


def test_full_export_and_adoption_are_for_global_admins(
    app: FastAPI, db: Session, lead: Api
) -> None:
    assert lead.get("/admin/export.csv").status_code == 403
    admin = signed_in(app, make_user(db, "admin@example.com", is_admin=True))
    _issue(lead, "Counted")
    assert admin.get("/admin/export.csv").status_code == 200
    adoption = admin.get("/admin/adoption").json()
    mkt = next(p for p in adoption["projects"] if p["project"]["key"] == "MKT")
    assert mkt["members"] == 1 and mkt["active_last_7_days"] == 1 and mkt["active_share"] == 1.0
    assert mkt["weeks"][0]["created"] == 1


def test_adoption_counts_each_team_and_week_with_a_fixed_number_of_questions(
    app: FastAPI, db: Session, lead: Api
) -> None:
    admin = signed_in(app, make_user(db, "admin@example.com", is_admin=True))
    quiet = make_user(db, "quiet@example.com", "Quiet")  # never signed in
    left = make_user(db, "left@example.com", "Left")
    make_project(db, "OPS", {quiet: "member", left: "member"})
    make_project(db, "OLD", {quiet: "member"})
    db.execute(text("UPDATE users SET is_active = false WHERE email = 'left@example.com'"))
    db.execute(text("UPDATE projects SET is_archived = true WHERE key = 'OLD'"))
    recent, older, closed, deleted = (_issue(lead, title) for title in "abcd")
    db.execute(
        text("UPDATE issues SET created_at = now() - interval '10 days' WHERE id = :id"),
        {"id": older["id"]},
    )
    db.execute(
        text(
            "UPDATE issues SET created_at = now() - interval '24 days', "
            "resolved_at = now() - interval '15 days' WHERE id = :id"
        ),
        {"id": closed["id"]},
    )
    db.execute(text("UPDATE issues SET deleted_at = now() WHERE id = :id"), {"id": deleted["id"]})
    db.commit()

    statements: list[str] = []

    def note(_c: object, _cur: object, statement: str, *_: object) -> None:
        statements.append(statement)

    engine = app.state.db.engine
    event.listen(engine, "before_cursor_execute", note)
    try:
        report = admin.get("/admin/adoption").json()
    finally:
        event.remove(engine, "before_cursor_execute", note)
    teams = {p["project"]["key"]: p for p in report["projects"]}
    assert set(teams) == {"MKT", "OPS"}
    mkt, ops = teams["MKT"], teams["OPS"]
    assert (mkt["members"], mkt["active_last_7_days"], mkt["active_share"]) == (1, 1, 1.0)
    assert [(w["created"], w["closed"]) for w in mkt["weeks"]] == [(1, 0), (1, 0), (0, 1), (1, 0)]
    assert (ops["members"], ops["active_last_7_days"], ops["active_share"]) == (1, 0, 0.0)
    assert [(w["created"], w["closed"]) for w in ops["weeks"]] == [(0, 0)] * 4
    # The same few questions however many teams there are (it was ten for each team).
    assert len(statements) <= 12
    assert recent["key"].startswith("MKT-")
