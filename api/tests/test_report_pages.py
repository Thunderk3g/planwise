"""The Reports area: project status, all projects and time by person."""

from __future__ import annotations

import csv
import io
from dataclasses import dataclass
from datetime import date, timedelta
from typing import Any

import pytest
from fastapi import FastAPI
from sqlalchemy import select
from sqlalchemy.orm import Session

from app.config import Settings
from app.models import AuditEvent
from app.services.common import local_today
from app.services.reports import BOM
from tests.helpers import Api, error_code, make_project, make_user, signed_in, statuses


@dataclass
class World:
    today: date
    admin: Api  # global admin
    lead: Api  # admin of MKT, member of WEB
    member: Api  # member of MKT, admin of WEB
    viewer: Api  # viewer of MKT, administers nothing
    outsider: Api  # admin of OPS only


def _task(api: Api, key: str, title: str, **fields: Any) -> dict[str, Any]:
    response = api.post(f"/projects/{key}/issues", json={"title": title, **fields})
    assert response.status_code == 201, response.text
    return response.json()


def _log(api: Api, issue: dict[str, Any], hours: float, day: date, **fields: Any) -> str:
    response = api.post(
        f"/issues/{issue['key']}/time-logs",
        json={"hours": hours, "log_date": str(day), **fields},
    )
    assert response.status_code == 201, response.text
    return str(response.json()["id"])


@pytest.fixture
def world(app: FastAPI, db: Session, settings: Settings) -> World:
    today = local_today(settings.tz)
    admin = make_user(db, "admin@example.com", "Sita Admin", is_admin=True)
    lead = make_user(db, "lead@example.com", "Asha Lead")
    member = make_user(db, "member@example.com", "Bikash Member")
    viewer = make_user(db, "viewer@example.com", "Vera Viewer")
    outsider = make_user(db, "outsider@example.com", "Oscar Outsider")
    mkt = make_project(
        db, "MKT", {lead: "admin", member: "member", viewer: "viewer"}, name="Marketing"
    )
    make_project(db, "WEB", {member: "admin", lead: "member"}, name="Website")
    make_project(db, "OPS", {outsider: "admin"}, name="Hidden operations")
    done = str(statuses(db, mkt)["Done"].id)
    w = World(
        today,
        signed_in(app, admin),
        signed_in(app, lead),
        signed_in(app, member),
        signed_in(app, viewer),
        signed_in(app, outsider),
    )

    # MKT: one phase with one list, and two tasks outside any phase.
    phase = w.lead.post("/projects/MKT/phases", json={"name": "Plan"}).json()
    research = w.lead.post(
        "/projects/MKT/task-lists", json={"name": "Research", "phase_id": phase["id"]}
    ).json()["id"]
    brief = _task(w.lead, "MKT", "Write the brief", task_list_id=research, estimate_hours=10)
    outline = _task(w.lead, "MKT", "Outline", parent_task_id=brief["id"], estimate_hours=3)
    draft = _task(w.lead, "MKT", "Draft", parent_task_id=brief["id"], estimate_hours=5)
    interview = _task(w.lead, "MKT", "Interview", task_list_id=research, estimate_hours=4)
    loose = _task(w.lead, "MKT", "Loose task")
    _task(
        w.lead,
        "MKT",
        "=SUM(1) is broken",
        type="bug",
        priority=1,
        due_date=str(today - timedelta(days=3)),
        assignee_id=str(member.id),
    )
    assert w.lead.patch(f"/issues/{outline['key']}", json={"status_id": done}).status_code == 200

    # Hours in MKT: approved, pending and rejected inside the last 30 days, one log long before.
    approved = _log(w.member, interview, 2, today)
    _log(w.member, draft, 1.5, today - timedelta(days=1), is_billable=False)
    rejected = _log(w.lead, loose, 3, today - timedelta(days=2))
    _log(w.member, interview, 4, today - timedelta(days=60))
    assert w.lead.post(f"/projects/MKT/time-logs/{approved}/approve").status_code == 200
    assert w.lead.post(f"/projects/MKT/time-logs/{rejected}/reject").status_code == 200

    # WEB: the lead logs an hour as an ordinary member. OPS: nobody else may see it.
    _log(w.lead, _task(w.member, "WEB", "Home page"), 1, today)
    _log(w.outsider, _task(w.outsider, "OPS", "Hidden task"), 5, today)
    return w


def figures(report: dict[str, Any]) -> dict[str, Any]:
    return {figure["label"]: figure["value"] for figure in report["summary"]}


def table(report: dict[str, Any], table_id: str) -> dict[str, Any]:
    return next(t for t in report["tables"] if t["id"] == table_id)


def csv_rows(response: Any) -> list[list[str]]:
    assert response.status_code == 200, response.text
    assert response.headers["content-disposition"].startswith("attachment;")
    text = response.content.decode("utf-8")
    assert text.startswith(BOM)
    return list(csv.reader(io.StringIO(text.removeprefix(BOM))))


def test_project_status_report(world: World) -> None:
    report = world.lead.get("/projects/MKT/reports/status").json()
    assert report["title"] == "Project status: Marketing"
    assert report["generated_by"] == "Asha Lead" and report["timezone"] == "Asia/Kathmandu"
    # With no dates chosen: the last 30 days, up to today.
    assert report["period"] == {
        "start_date": str(world.today - timedelta(days=29)),
        "end_date": str(world.today),
    }
    shown = figures(report)
    assert shown["Complete"] == 20  # 1 of 5 tasks: a parent is counted through its sub-tasks
    assert shown["Overdue tasks"] == 1 and shown["Open bugs"] == 1
    assert shown["Estimated hours"] == 12  # the parent's own 10 h is covered by its sub-tasks
    # Rejected time (the lead's 3 h) is not counted as logged (B-02).
    assert shown["Hours logged to date"] == 7.5
    assert shown["Hours logged"] == 3.5  # the log 60 days ago is outside the period
    assert shown["Tasks created"] == 6 and shown["Tasks finished"] == 1
    assert shown["Bugs opened"] == 1 and shown["Bugs fixed"] == 0
    # Position figures are marked apart from what happened in the period.
    basis = {figure["label"]: figure["basis"] for figure in report["summary"]}
    assert basis["Complete"] == "position" and basis["Hours logged"] == "activity"

    phases = table(report, "phases")
    rows = {row["phase"]: row for row in phases["rows"]}
    assert rows["Plan"]["done"] == 1 and rows["Plan"]["tasks"] == 3
    assert rows["Plan"]["percent"] == 33 and rows["Plan"]["estimated"] == 12
    assert rows["Plan"]["logged"] == 7.5
    outside = rows["Outside any phase"]
    assert outside["tasks"] == 2 and outside["logged"] == 0  # its 3 h were rejected
    # The phase rows add up to the whole project.
    assert phases["total"]["tasks"] == 5 and phases["total"]["logged"] == 7.5

    overdue = table(report, "overdue")["rows"]
    assert [(row["key"], row["assignee"], row["days_late"]) for row in overdue] == [
        ("MKT-6", "Bikash Member", 3)
    ]

    hours = table(report, "hours")
    by_person = {row["person"]: row for row in hours["rows"]}
    assert by_person["Bikash Member"] == {
        "person": "Bikash Member",
        "logged": 3.5,
        "approved": 2.0,
        "pending": 1.5,
        "rejected": 0.0,
        "billable": 2.0,
        "billable_approved": 2.0,
    }
    assert by_person["Asha Lead"]["rejected"] == 3.0
    total = hours["total"]
    assert total["logged"] == total["approved"] + total["pending"] == 3.5
    assert total["rejected"] == 3.0  # listed on its own, not part of "logged"
    assert total["billable"] == 2.0 and total["billable_approved"] == 2.0


def test_the_period_changes_activity_but_not_position(world: World) -> None:
    start = world.today - timedelta(days=70)
    wide = world.lead.get(f"/projects/MKT/reports/status?start_date={start}").json()
    assert figures(wide)["Hours logged"] == 7.5
    past = world.lead.get(
        f"/projects/MKT/reports/status?start_date={start}&end_date={start + timedelta(days=20)}"
    ).json()
    assert figures(past)["Hours logged"] == 4.0 and figures(past)["Tasks created"] == 0
    assert figures(past)["Complete"] == 20  # completion is always as of now
    assert table(past, "hours")["rows"][0]["person"] == "Bikash Member"

    backwards = world.lead.get(
        f"/projects/MKT/reports/status?start_date={world.today}&end_date={start}"
    )
    assert backwards.status_code == 422
    assert backwards.json()["error"]["details"]["fields"][0]["field"] == "end_date"
    too_long = world.lead.get("/reports/time?start_date=2020-01-01&end_date=2026-12-01")
    assert too_long.status_code == 422


def test_a_project_with_nothing_in_it(world: World, db: Session) -> None:
    make_project(db, "NEW", name="Brand new")
    report = world.admin.get("/projects/NEW/reports/status").json()
    assert figures(report)["Complete"] == 0 and figures(report)["Hours logged"] == 0
    assert table(report, "phases")["rows"] == [] and table(report, "phases")["total"]["tasks"] == 0
    assert table(report, "overdue")["rows"] == [] and table(report, "hours")["total"] is None


def test_status_csv_is_for_project_admins_and_audited(world: World, db: Session) -> None:
    assert world.viewer.get("/projects/MKT/reports/status").json()["can_export"] is False
    assert world.member.get("/projects/MKT/reports/status.csv").status_code == 403
    assert world.outsider.get("/projects/MKT/reports/status.csv").status_code == 404
    response = world.lead.get("/projects/MKT/reports/status.csv")
    rows = csv_rows(response)
    assert rows[0] == ["Project status: Marketing"]
    assert (
        f"planwise-project-status-mkt-{world.today - timedelta(days=29)}"
        in (response.headers["content-disposition"])
    )
    assert ["Complete", "20", "As of now", "1 of 5 tasks done"] in rows
    assert ["Phases", "As of now"] in rows and ["Hours by person", "In the period"] in rows
    # A title that starts like a formula is quoted, so a spreadsheet won't run it.
    assert any(row[:2] == ["MKT-6", "'=SUM(1) is broken"] for row in rows)
    event = db.scalar(select(AuditEvent).where(AuditEvent.action == "report.csv"))
    assert event is not None and event.details["report"] == "project_status"
    assert event.details["end_date"] == str(world.today)


def test_all_projects_report_shows_only_visible_projects(world: World) -> None:
    report = world.lead.get("/reports/projects").json()
    rows = {row["key"]: row for row in table(report, "projects")["rows"]}
    assert set(rows) == {"MKT", "WEB"} and report["scope"].startswith("2 projects you can see.")
    # The row for a project equals that project's own status report.
    status = world.lead.get("/projects/MKT/reports/status").json()
    whole = table(status, "phases")["total"]
    for name in ("done", "tasks", "percent", "estimated", "logged"):
        assert rows["MKT"][name] == whole[name], name
    assert rows["MKT"]["overdue"] == 1 and rows["MKT"]["open_bugs"] == 1
    assert rows["MKT"]["period_hours"] == 3.5 and rows["MKT"]["period_approved"] == 2.0
    assert rows["WEB"]["period_hours"] == 1.0
    total = table(report, "projects")["total"]
    assert total["tasks"] == 6 and total["period_hours"] == 4.5
    assert figures(report)["Projects"] == 2

    assert "Hidden" not in world.lead.get("/reports/projects").text
    theirs = table(world.outsider.get("/reports/projects").json(), "projects")["rows"]
    assert {row["key"] for row in theirs} == {"OPS"}
    everything = world.admin.get("/reports/projects").json()
    assert {row["key"] for row in table(everything, "projects")["rows"]} == {"MKT", "WEB", "OPS"}
    assert world.admin.post("/projects/OPS/archive").status_code == 200
    after = world.admin.get("/reports/projects").json()
    assert {row["key"] for row in table(after, "projects")["rows"]} == {"MKT", "WEB"}

    # The CSV holds only the projects the reader administers; with none there is no file.
    assert world.viewer.get("/reports/projects").json()["can_export"] is False
    assert world.viewer.get("/reports/projects.csv").status_code == 403
    rows_csv = csv_rows(world.lead.get("/reports/projects.csv"))
    assert any(row[:2] == ["MKT", "Marketing"] for row in rows_csv)
    assert not any(row[:1] == ["WEB"] for row in rows_csv)


def test_time_report_follows_who_may_see_whose_hours(world: World, db: Session) -> None:
    def people(api: Api, query: str = "") -> dict[str, float]:
        response = api.get("/reports/time" + query)
        assert response.status_code == 200, response.text
        return {row["person"]: row["logged"] for row in table(response.json(), "people")["rows"]}

    # A project admin sees everyone in that project, and only their own hours elsewhere.
    assert people(world.lead) == {"Asha Lead": 1.0, "Bikash Member": 3.5}  # 3 h rejected
    assert people(world.member) == {"Bikash Member": 3.5, "Asha Lead": 1.0}
    assert people(world.viewer) == {}
    assert people(world.outsider) == {"Oscar Outsider": 5.0}
    assert people(world.admin) == {"Asha Lead": 1.0, "Bikash Member": 3.5, "Oscar Outsider": 5.0}

    report = world.lead.get("/reports/time").json()
    assert "the 1 project you administer" in report["scope"]
    assert "Your own hours." in world.viewer.get("/reports/time").json()["scope"]
    assert world.admin.get("/reports/time").json()["scope"] == "Everyone's hours in every project."
    detail = table(report, "detail")
    assert [(row["person"], row["key"]) for row in detail["rows"]] == [
        ("Asha Lead", "MKT"),
        ("Asha Lead", "WEB"),
        ("Bikash Member", "MKT"),
    ]
    total = detail["total"]
    assert total["logged"] == total["approved"] + total["pending"] == 4.5
    assert total["rejected"] == 3.0
    assert figures(report)["Pending approval"] == 2.5

    # One row per entry: who, which project and task, how long, which day.
    entries = table(report, "entries")["rows"]
    assert {row["person"] for row in entries} == {"Asha Lead", "Bikash Member"}
    assert all(row["key"].split("-")[0] in ("MKT", "WEB") for row in entries)
    assert [row["log_date"] for row in entries] == sorted(
        (row["log_date"] for row in entries), reverse=True
    )
    assert sum(r["hours"] for r in entries if r["approval"] != "Rejected") == total["logged"]
    assert {"Rejected"} <= {row["approval"] for row in entries}
    # Every entry says when it was entered; the time of the work shows when one was given.
    assert all(row["logged_at"] for row in entries)
    assert all("work_time" in row for row in entries)

    # One person at a time.
    bikash = world.member.user["id"]  # type: ignore[index]
    only = world.lead.get(f"/reports/time?person={bikash}").json()
    assert {row["person"] for row in table(only, "entries")["rows"]} == {"Bikash Member"}
    assert only["scope"].startswith("Bikash Member only.")

    # One project at a time; a project the reader can't see reads as missing.
    assert people(world.lead, "?project=mkt") == {"Asha Lead": 0.0, "Bikash Member": 3.5}
    assert people(world.lead, "?project=WEB") == {"Asha Lead": 1.0}
    assert error_code(world.lead.get("/reports/time?project=OPS")) == "not_found"
    for text in ("Oscar", "Hidden", "OPS"):
        assert text not in world.lead.get("/reports/time").text

    # A deactivated person stays in the report, marked as such.
    assert (
        world.admin.patch(
            f"/admin/users/{world.member.user['id']}",  # type: ignore[index]
            json={"is_active": False},
        ).status_code
        == 200
    )
    assert "Bikash Member (deactivated)" in people(world.lead)


def test_time_csv_holds_administered_projects_only(world: World, db: Session) -> None:
    assert world.viewer.get("/reports/time.csv").status_code == 403
    rows = csv_rows(world.lead.get("/reports/time.csv"))
    assert rows[0] == ["Time by person"]
    assert ["Asha Lead", "MKT", "Marketing", "0.0", "0.0", "0.0", "3.0", "0.0", "0.0"] in rows
    assert not any("WEB" in row for row in rows)  # the lead is only a member there
    one = csv_rows(world.member.get("/reports/time.csv?project=WEB"))
    assert ["Asha Lead", "WEB", "Website", "1.0", "0.0", "1.0", "0.0", "1.0", "0.0"] in one
    events = db.scalars(select(AuditEvent).where(AuditEvent.action == "report.csv")).all()
    actions = [event.details["report"] for event in events]
    assert actions == ["time_by_person", "time_by_person"]
