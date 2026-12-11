"""Sprints, the project dashboard, CSV export and adoption (Phase 6)."""

from __future__ import annotations

import csv
import io

import pytest
from fastapi import FastAPI
from sqlalchemy import select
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
