"""Phases, task lists, sub-tasks, roll-up, dependencies, time, templates and the rest of the
demo features."""

from __future__ import annotations

import uuid
from datetime import date, timedelta
from typing import Any

import pytest
from fastapi import FastAPI
from sqlalchemy import select
from sqlalchemy.orm import Session

from app.models import Issue, Notification, ProjectMember, User
from tests.helpers import Api, error_code, make_project, make_user, signed_in, statuses

TODAY = date.today()


@pytest.fixture
def people(db: Session) -> dict[str, User]:
    return {
        "admin": make_user(db, "admin@example.com", "Sita Admin", is_admin=True),
        "lead": make_user(db, "lead@example.com", "Asha Lead"),
        "member": make_user(db, "member@example.com", "Bikash Member"),
        "outsider": make_user(db, "outsider@example.com", "Oscar Outsider"),
    }


@pytest.fixture
def lead(app: FastAPI, db: Session, people: dict[str, User]) -> Api:
    make_project(db, "MKT", {people["lead"]: "admin", people["member"]: "member"})
    make_project(db, "OPS", {people["outsider"]: "admin"})
    return signed_in(app, people["lead"])


def task(api: Api, title: str, **fields: Any) -> dict[str, Any]:
    response = api.post("/projects/MKT/issues", json={"title": title, **fields})
    assert response.status_code == 201, response.text
    return response.json()


def status_id(db: Session, name: str, key: str = "MKT") -> str:
    from app.models import Project

    project = db.scalar(select(Project).where(Project.key == key))
    return str(statuses(db, project)[name].id)


def test_phases_task_lists_and_roll_up(lead: Api, db: Session) -> None:
    phase = lead.post(
        "/projects/MKT/phases",
        json={
            "name": "Plan",
            "start_date": str(TODAY),
            "end_date": str(TODAY + timedelta(days=9)),
        },
    )
    assert phase.status_code == 201, phase.text
    task_list = lead.post(
        "/projects/MKT/task-lists", json={"name": "Research", "phase_id": phase.json()["id"]}
    ).json()
    done = status_id(db, "Done")
    parent = task(lead, "Write the brief", task_list_id=task_list["id"], estimate_hours=10)
    first = task(lead, "Outline", parent_task_id=parent["id"], estimate_hours=3)
    task(lead, "Draft", parent_task_id=parent["id"], estimate_hours=5)
    task(lead, "Interview customers", task_list_id=task_list["id"], estimate_hours=4)
    # A sub-task sits in its parent's list, and goes one level deep.
    assert first["task_list"]["id"] == task_list["id"]
    assert first["parent_task"]["key"] == parent["key"]
    deeper = lead.post(
        "/projects/MKT/issues", json={"title": "Too deep", "parent_task_id": first["id"]}
    )
    assert deeper.status_code == 422
    assert lead.patch(f"/issues/{first['key']}", json={"status_id": done}).status_code == 200

    outline = lead.get("/projects/MKT/outline").json()
    # Leaves: Outline (done), Draft, Interview customers. The parent is not a leaf.
    assert outline["project"]["rollup"]["task_count"] == 3
    assert outline["project"]["rollup"]["done_count"] == 1
    assert outline["project"]["rollup"]["percent_complete"] == 33
    # The parent's own 10 hours give way to its sub-tasks' 3 + 5.
    assert outline["phases"][0]["rollup"]["estimate_hours"] == 12
    assert outline["task_lists"][0]["rollup"]["task_count"] == 3
    by_key = {t["key"]: t for t in outline["tasks"]}
    assert by_key[parent["key"]]["subtasks"] == {"total": 2, "done": 1}
    assert by_key[parent["key"]]["percent_complete"] == 50

    projects = {p["key"]: p for p in lead.get("/projects").json()}
    assert projects["MKT"]["percent_complete"] == 33
    assert projects["MKT"]["phase_count"] == 1
    stats = lead.get("/projects/MKT/stats").json()
    assert stats["phases"][0]["name"] == "Plan"
    assert stats["phases"][0]["percent_complete"] == 33

    listed = lead.get(f"/projects/MKT/issues?phase={phase.json()['id']}").json()["items"]
    assert len(listed) == 4
    # Deleting the list keeps its tasks; deleting the phase keeps its lists.
    assert lead.delete(f"/projects/MKT/phases/{phase.json()['id']}").status_code == 204
    assert lead.get("/projects/MKT/outline").json()["task_lists"][0]["phase_id"] is None
    assert lead.delete(f"/projects/MKT/task-lists/{task_list['id']}").status_code == 204
    assert lead.get(f"/issues/{parent['key']}").json()["task_list"] is None


def test_references_must_stay_inside_the_project(
    app: FastAPI, lead: Api, db: Session, people: dict[str, User]
) -> None:
    other = signed_in(app, people["outsider"])
    foreign_phase = other.post("/projects/OPS/phases", json={"name": "Elsewhere"}).json()
    foreign_list = other.post("/projects/OPS/task-lists", json={"name": "Elsewhere"}).json()
    foreign_task = other.post("/projects/OPS/issues", json={"title": "Elsewhere"}).json()
    for body in (
        {"title": "x", "task_list_id": foreign_list["id"]},
        {"title": "x", "parent_task_id": foreign_task["id"]},
    ):
        response = lead.post("/projects/MKT/issues", json=body)
        assert response.status_code == 422, response.text
    response = lead.post(
        "/projects/MKT/task-lists", json={"name": "x", "phase_id": foreign_phase["id"]}
    )
    assert response.status_code == 422
    mine = task(lead, "Mine")
    response = lead.post(
        f"/issues/{mine['key']}/dependencies", json={"predecessor_key": foreign_task["key"]}
    )
    assert response.status_code == 422
    # Another project's phase is simply not found under this project's path.
    assert lead.patch(f"/projects/MKT/phases/{foreign_phase['id']}", json={}).status_code == 404


def test_dependencies_refuse_circles(lead: Api) -> None:
    first, second, third = (task(lead, name) for name in ("First", "Second", "Third"))
    link = lead.post(
        f"/issues/{second['key']}/dependencies", json={"predecessor_key": first["key"]}
    )
    assert link.status_code == 201, link.text
    assert [b["key"] for b in link.json()["blocked_by"]] == [first["key"]]
    assert (
        lead.post(
            f"/issues/{third['key']}/dependencies", json={"predecessor_key": second["key"].lower()}
        ).status_code
        == 201
    )
    circle = lead.post(
        f"/issues/{first['key']}/dependencies", json={"predecessor_key": third["key"]}
    )
    assert circle.status_code == 422
    assert "circle" in circle.json()["error"]["message"]
    assert lead.get(f"/issues/{first['key']}").json()["blocks"][0]["key"] == second["key"]
    outline = lead.get("/projects/MKT/outline").json()
    assert len(outline["dependencies"]) == 2
    removed = lead.delete(f"/issues/{second['key']}/dependencies/{first['id']}")
    assert removed.status_code == 200
    assert removed.json()["blocked_by"] == []
    fields = [e["field"] for e in lead.get(f"/issues/{second['key']}/history").json()]
    assert fields.count("dependency") == 2


def test_time_logs_timesheet_and_approval(
    app: FastAPI, lead: Api, db: Session, people: dict[str, User]
) -> None:
    member = signed_in(app, people["member"])
    item = task(lead, "Print flyers", assignee_id=str(people["member"].id), estimate_hours=6)
    log = member.post(
        f"/issues/{item['key']}/time-logs",
        json={"hours": 2.5, "log_date": str(TODAY), "note": "Proofs"},
    )
    assert log.status_code == 201, log.text
    assert member.post(f"/issues/{item['key']}/time-logs", json={"hours": 30}).status_code == 422
    assert lead.get(f"/issues/{item['key']}").json()["logged_hours"] == 2.5
    assert lead.get(f"/issues/{item['key']}/time-logs").json()["total_hours"] == 2.5

    # The time of day of the work, if given; with both times the hours follow from them.
    timed = member.post(
        f"/issues/{item['key']}/time-logs",
        json={"log_date": str(TODAY), "start_time": "10:00", "end_time": "11:30"},
    )
    assert timed.status_code == 201, timed.text
    assert timed.json()["hours"] == 1.5
    assert (timed.json()["start_time"], timed.json()["end_time"]) == ("10:00", "11:30")
    with_break = {"hours": 1, "start_time": "13:00", "end_time": "15:00"}
    assert member.post(f"/issues/{item['key']}/time-logs", json=with_break).json()["hours"] == 1
    for bad in (
        {"start_time": "10:00"},  # no hours and no end
        {"hours": 1, "end_time": "10:00"},  # an end without a start
        {"start_time": "11:00", "end_time": "10:00"},
        {"hours": 3, "start_time": "10:00", "end_time": "11:00"},  # more than the span
    ):
        assert member.post(f"/issues/{item['key']}/time-logs", json=bad).status_code == 422, bad
    timed_id = timed.json()["id"]
    moved = member.patch(
        f"/projects/MKT/time-logs/{timed_id}", json={"start_time": "09:00", "end_time": "12:00"}
    )
    assert moved.json()["hours"] == 3
    assert member.patch(f"/projects/MKT/time-logs/{timed_id}", json={"hours": 5}).status_code == 422
    for extra in member.get(f"/issues/{item['key']}/time-logs").json()["items"]:
        if extra["start_time"]:
            assert member.delete(f"/projects/MKT/time-logs/{extra['id']}").status_code == 204

    sheet = member.get(f"/timesheet?week={TODAY}").json()
    row = next(r for r in sheet["rows"] if r["issue"]["key"] == item["key"])
    assert row["cells"][str(TODAY)]["hours"] == 2.5
    assert sheet["total"] == 2.5
    # A timesheet cell holds the day's total: setting it replaces what was there.
    cell = member.put(
        f"/issues/{item['key']}/time-logs/day", json={"log_date": str(TODAY), "hours": 4}
    )
    assert cell.status_code == 200, cell.text
    assert member.get(f"/timesheet?week={TODAY}").json()["total"] == 4
    log_id = member.get(f"/issues/{item['key']}/time-logs").json()["items"][0]["id"]

    # Only project admins decide; the author can't change an approved log.
    assert member.get("/approvals").json()["items"] == []
    assert member.post(f"/projects/MKT/time-logs/{log_id}/approve").status_code == 403
    waiting = lead.get("/approvals").json()
    assert [i["id"] for i in waiting["items"]] == [log_id]
    assert lead.post(f"/projects/MKT/time-logs/{log_id}/approve").json()["approval"] == "approved"
    assert member.patch(f"/projects/MKT/time-logs/{log_id}", json={"hours": 1}).status_code == 409
    assert (
        member.put(
            f"/issues/{item['key']}/time-logs/day", json={"log_date": str(TODAY), "hours": 1}
        ).status_code
        == 409
    )
    assert lead.get("/approvals").json()["items"] == []
    stats = lead.get("/projects/MKT/stats").json()
    assert stats["hours_by_person"][0]["hours"] == 4
    assert stats["rollup"]["logged_hours"] == 4

    # People change only their own time.
    own = lead.post(f"/issues/{item['key']}/time-logs", json={"hours": 1}).json()
    assert member.delete(f"/projects/MKT/time-logs/{own['id']}").status_code == 403
    assert lead.delete(f"/projects/MKT/time-logs/{own['id']}").status_code == 204


def test_hours_by_person_are_summed_per_person(
    app: FastAPI, lead: Api, people: dict[str, User]
) -> None:
    member = signed_in(app, people["member"])
    item = task(lead, "Shared work")
    url = f"/issues/{item['key']}/time-logs"
    member.post(url, json={"hours": 2, "log_date": str(TODAY), "is_billable": False})
    member.post(url, json={"hours": 1.5, "log_date": str(TODAY - timedelta(days=1))})
    refused = member.post(url, json={"hours": 8, "log_date": str(TODAY - timedelta(days=2))})
    lead.post(f"/projects/MKT/time-logs/{refused.json()['id']}/reject")
    lead.post(url, json={"hours": 1.25, "log_date": str(TODAY)})

    rows = lead.get("/projects/MKT/stats").json()["hours_by_person"]
    assert [(r["user"]["display_name"], r["hours"], r["billable_hours"]) for r in rows] == [
        ("Bikash Member", 3.5, 1.5),
        ("Asha Lead", 1.25, 1.25),
    ]


def test_home_shows_the_newest_changes_across_projects(
    lead: Api, db: Session, people: dict[str, User]
) -> None:
    """The newest twelve, whichever project they are in; never a deleted item's, never
    another team's."""
    make_project(db, "DEV", {people["lead"]: "member"})
    old = [task(lead, f"Old {n}") for n in range(8)]
    gone = task(lead, "Thrown away")
    assert lead.delete(f"/issues/{gone['key']}").status_code == 200
    new = []
    for n in range(7):
        created = lead.post("/projects/DEV/issues", json={"title": f"New {n}"})
        assert created.status_code == 201, created.text
        new.append(created.json())

    recent = lead.get("/home").json()["recent"]
    assert [r["issue"]["key"] for r in recent] == [i["key"] for i in reversed(new)] + [
        i["key"] for i in reversed(old[3:])
    ]
    assert recent[0]["actor"] == "Asha Lead" and recent[0]["kind"] == "created"
    assert recent[0]["issue"]["title"] == "New 6"
    assert recent == sorted(recent, key=lambda r: r["created_at"], reverse=True)


def test_rejected_time_does_not_count_as_logged(
    app: FastAPI, lead: Api, people: dict[str, User]
) -> None:
    """B-02, as in the report: 2 h rejected + 1.5 h approved on a 2 h estimate."""
    member = signed_in(app, people["member"])
    item = task(lead, "Reverse calculation", estimate_hours=2)
    url = f"/issues/{item['key']}/time-logs"
    rejected = member.post(url, json={"hours": 2, "log_date": str(TODAY), "is_billable": False})
    approved = member.post(url, json={"hours": 1.5, "log_date": str(TODAY)})
    lead.post(f"/projects/MKT/time-logs/{rejected.json()['id']}/reject")
    lead.post(f"/projects/MKT/time-logs/{approved.json()['id']}/approve")

    logs = lead.get(url).json()
    assert len(logs["items"]) == 2  # the rejected entry stays listed, as a record
    assert (logs["total_hours"], logs["billable_hours"], logs["rejected_hours"]) == (1.5, 1.5, 2)
    assert lead.get(f"/issues/{item['key']}").json()["logged_hours"] == 1.5  # not over 2 h
    stats = lead.get("/projects/MKT/stats").json()
    assert stats["rollup"]["logged_hours"] == 1.5
    assert stats["hours_by_person"][0]["hours"] == 1.5
    sheet = member.get(f"/timesheet?week={TODAY}").json()
    row = next(r for r in sheet["rows"] if r["issue"]["key"] == item["key"])
    assert row["total"] == 1.5 and sheet["total"] == 1.5


def test_new_project_from_a_template_with_owner_group_and_dates(
    app: FastAPI, db: Session, people: dict[str, User]
) -> None:
    admin = signed_in(app, people["admin"])
    gallery = admin.get("/project-templates").json()
    assert {"product-launch", "software-release", "event", "onboarding"} <= {
        t["key"] for t in gallery
    }
    group = admin.post("/project-groups", json={"name": "Marketing"})
    assert group.status_code == 201
    assert admin.post("/project-groups", json={"name": "marketing"}).status_code == 422
    response = admin.post(
        "/projects",
        json={
            "key": "LNCH",
            "name": "Spring launch",
            "owner_id": str(people["lead"].id),
            "group_id": group.json()["id"],
            "start_date": str(TODAY),
            "is_strict": True,
            "template_key": "product-launch",
        },
    )
    assert response.status_code == 201, response.text
    project = response.json()
    assert project["owner"]["display_name"] == "Asha Lead"
    assert project["group"]["name"] == "Marketing"
    assert project["phase_count"] == 3
    assert project["task_count"] > 15
    assert project["end_date"] == str(TODAY + timedelta(days=31))
    # The owner becomes a project admin.
    assert db.get(ProjectMember, (project["id"], people["lead"].id)).role == "admin"
    outline = admin.get("/projects/LNCH/outline").json()
    assert [p["name"] for p in outline["phases"]] == ["Plan", "Build", "Launch"]
    assert outline["phases"][0]["start_date"] == str(TODAY)
    assert outline["dependencies"]
    assert any(t["subtasks"]["total"] == 3 for t in outline["tasks"])
    assert admin.get("/project-groups").json()[0]["project_count"] == 1

    # Strict project: task dates stay inside the project's dates.
    late = admin.post(
        "/projects/LNCH/issues",
        json={"title": "Too late", "due_date": str(TODAY + timedelta(days=90))},
    )
    assert late.status_code == 422
    assert "strict" in late.json()["error"]["message"]
    backwards = admin.post(
        "/projects/LNCH/issues",
        json={"title": "x", "start_date": str(TODAY + timedelta(days=3)), "due_date": str(TODAY)},
    )
    assert backwards.status_code == 422
    assert (
        admin.post(
            "/projects", json={"key": "BAD", "name": "x", "template_key": "nope"}
        ).status_code
        == 422
    )


def test_project_tabs_can_be_switched_off(lead: Api) -> None:
    project = lead.get("/projects/MKT").json()
    assert project["modules"]["gantt"] is True
    changed = lead.patch("/projects/MKT", json={"modules": {"gantt": False, "pages": False}})
    assert changed.status_code == 200, changed.text
    assert changed.json()["modules"]["gantt"] is False
    assert changed.json()["modules"]["tasks"] is True
    assert lead.get("/projects/MKT").json()["modules"]["pages"] is False
    assert lead.patch("/projects/MKT", json={"modules": {"nope": False}}).status_code == 422


def test_pages(app: FastAPI, lead: Api, people: dict[str, User]) -> None:
    member = signed_in(app, people["member"])
    created = member.post(
        "/projects/MKT/pages", json={"title": "Brand guide", "body_md": "Use **blue**."}
    )
    assert created.status_code == 201, created.text
    page = created.json()
    assert "<strong>blue</strong>" in page["body_html"]
    assert [p["title"] for p in lead.get("/projects/MKT/pages").json()] == ["Brand guide"]
    edited = lead.patch(f"/projects/MKT/pages/{page['id']}", json={"body_md": "Use green."})
    assert edited.json()["updated_by"]["display_name"] == "Asha Lead"
    assert member.delete(f"/projects/MKT/pages/{page['id']}").status_code == 403
    assert lead.delete(f"/projects/MKT/pages/{page['id']}").status_code == 204
    assert lead.get(f"/projects/MKT/pages/{page['id']}").status_code == 404


def test_teams_add_their_people_to_a_project(
    app: FastAPI, lead: Api, db: Session, people: dict[str, User]
) -> None:
    admin = signed_in(app, people["admin"])
    newcomer = make_user(db, "new@example.com", "Deepa New")
    team = admin.post(
        "/teams",
        json={"name": "Design", "user_ids": [str(newcomer.id), str(people["member"].id)]},
    )
    assert team.status_code == 201, team.text
    assert len(team.json()["members"]) == 2
    assert lead.post("/teams", json={"name": "Mine"}).status_code == 403
    assert [t["name"] for t in lead.get("/teams").json()] == ["Design"]
    added = lead.post(f"/projects/MKT/teams/{team.json()['id']}/add", json={"role": "member"})
    assert added.status_code == 200, added.text
    assert added.json() == {"team": "Design", "added": 1, "already_members": 1}
    members = {m["user"]["display_name"] for m in lead.get("/projects/MKT/members").json()}
    assert "Deepa New" in members
    renamed = admin.patch(f"/teams/{team.json()['id']}", json={"user_ids": []})
    assert renamed.json()["members"] == []
    assert admin.delete(f"/teams/{team.json()['id']}").status_code == 204


def test_custom_fields(lead: Api) -> None:
    region = lead.post(
        "/projects/MKT/fields",
        json={"name": "Region", "kind": "select", "options": ["East", "West"]},
    )
    assert region.status_code == 201, region.text
    cost = lead.post("/projects/MKT/fields", json={"name": "Cost", "kind": "number"}).json()
    assert lead.post("/projects/MKT/fields", json={"name": "region"}).status_code == 422
    region_id = region.json()["id"]
    item = task(lead, "Flyers", custom_fields={region_id: "East", cost["id"]: "1200"})
    assert item["custom_fields"] == {region_id: "East", cost["id"]: 1200}
    wrong = lead.patch(f"/issues/{item['key']}", json={"custom_fields": {region_id: "North"}})
    assert wrong.status_code == 422
    cleared = lead.patch(f"/issues/{item['key']}", json={"custom_fields": {region_id: ""}})
    assert cleared.json()["custom_fields"] == {cost["id"]: 1200}
    assert "Region" in [e["field"] for e in lead.get(f"/issues/{item['key']}/history").json()]
    assert lead.delete(f"/projects/MKT/fields/{cost['id']}").status_code == 204
    assert lead.get(f"/issues/{item['key']}").json()["custom_fields"] == {}
    assert [f["name"] for f in lead.get("/projects/MKT/fields").json()] == ["Region"]


def test_a_rule_runs_when_a_task_reaches_a_status(
    app: FastAPI, lead: Api, db: Session, people: dict[str, User]
) -> None:
    done = status_id(db, "Done")
    review = lead.post(
        "/projects/MKT/rules",
        json={
            "name": "Tell Bikash when work is done",
            "trigger": "status_changed",
            "to_status_id": done,
            "action": "notify_user",
            "action_user_id": str(people["member"].id),
        },
    )
    assert review.status_code == 201, review.text
    urgent = lead.post(
        "/projects/MKT/rules",
        json={
            "name": "New work goes to Bikash",
            "trigger": "created",
            "action": "assign_user",
            "action_user_id": str(people["member"].id),
        },
    )
    assert urgent.status_code == 201, urgent.text
    bad = lead.post(
        "/projects/MKT/rules",
        json={
            "name": "x",
            "trigger": "created",
            "action": "notify_user",
            "action_user_id": str(people["outsider"].id),
        },
    )
    assert bad.status_code == 422

    item = task(lead, "Order banners")
    assert item["assignee"]["display_name"] == "Bikash Member"
    db.execute(Notification.__table__.delete())
    db.commit()
    # The board move and the edit form share one status-change path, so both run the rule.
    moved = lead.post(f"/issues/{item['key']}/move", json={"status_id": done})
    assert moved.status_code == 200, moved.text
    kinds = db.scalars(
        select(Notification.kind).where(Notification.user_id == people["member"].id)
    ).all()
    assert "status_changed" in kinds

    off = lead.patch(f"/projects/MKT/rules/{urgent.json()['id']}", json={"is_active": False})
    assert off.json()["is_active"] is False
    assert task(lead, "Unassigned now")["assignee"] is None
    assert lead.delete(f"/projects/MKT/rules/{review.json()['id']}").status_code == 204
    assert len(lead.get("/projects/MKT/rules").json()) == 1


def test_a_rule_refuses_a_person_or_status_that_does_not_exist(
    lead: Api, db: Session, people: dict[str, User]
) -> None:
    nobody = "00000000-0000-0000-0000-000000000000"
    stranger = str(uuid.uuid4())
    body = {
        "name": "Tell Bikash",
        "trigger": "created",
        "action": "notify_user",
        "action_user_id": str(people["member"].id),
    }
    rule = lead.post("/projects/MKT/rules", json=body)
    assert rule.status_code == 201, rule.text
    path = f"/projects/MKT/rules/{rule.json()['id']}"

    def refused(response: Any, field: str, problem: str) -> None:
        assert response.status_code == 422, response.text
        assert response.json()["error"]["details"]["fields"] == [
            {"field": field, "problem": problem}
        ]

    for user_id in (nobody, stranger, str(people["outsider"].id), None):
        change = lead.patch(path, json={"action_user_id": user_id})
        refused(change, "action_user_id", "Choose a member of this project.")
        refused(
            lead.post("/projects/MKT/rules", json={**body, "action_user_id": user_id}),
            "action_user_id",
            "Choose a member of this project.",
        )
    for status in (nobody, stranger, status_id(db, "Done", "OPS")):
        change = lead.patch(path, json={"trigger": "status_changed", "to_status_id": status})
        refused(change, "to_status_id", "Choose a status from this project.")
    # A change that is refused changes nothing.
    kept = lead.get("/projects/MKT/rules").json()[0]
    assert kept["trigger"] == "created" and kept["action_user"]["id"] == str(people["member"].id)
    assert lead.patch(path, json={"action_user_id": str(people["lead"].id)}).status_code == 200


CLOCK_TIMES = [
    ("12:15Z", "12:15"),
    ("12:15+05:45", "12:15"),
    ("12:15:00-08:00", "12:15"),
    (44100, "12:15"),  # seconds since midnight
    (44100.5, "12:15"),
    ("12:15:30", "12:15"),
]


@pytest.mark.parametrize(("sent", "shown"), CLOCK_TIMES)
def test_a_time_log_reads_a_time_with_a_zone_or_in_seconds_as_the_clock_time(
    app: FastAPI, lead: Api, people: dict[str, User], sent: Any, shown: str
) -> None:
    member = signed_in(app, people["member"])
    item = task(lead, "Print flyers")
    url = f"/issues/{item['key']}/time-logs"
    log = member.post(url, json={"start_time": "09:15", "end_time": "11:45"})
    assert log.status_code == 201, log.text
    path = f"/projects/MKT/time-logs/{log.json()['id']}"

    # The end time alone, then the start time alone: each is compared with the stored one.
    later = member.patch(path, json={"end_time": sent})
    assert later.status_code == 200, later.text
    assert (later.json()["start_time"], later.json()["end_time"]) == ("09:15", shown)
    assert later.json()["hours"] == 3.0
    earlier = member.patch(path, json={"start_time": sent, "end_time": "14:15"})
    assert earlier.status_code == 200, earlier.text
    assert earlier.json()["start_time"] == shown
    # Seconds count towards the span, which is cut to whole minutes: 2 h, or 1 h 59 min.
    assert earlier.json()["hours"] == pytest.approx(2.0, abs=0.021)

    # A new log: one time with a zone and one without, either way round, and both with.
    for start, end in ((sent, "13:15"), ("11:15", sent), (sent, "13:15Z")):
        added = member.post(url, json={"start_time": start, "end_time": end})
        assert added.status_code == 201, added.text
        assert added.json()["hours"] == pytest.approx(1.0, abs=0.021)
    only_start = member.post(url, json={"hours": 1, "start_time": sent})
    assert only_start.status_code == 201, only_start.text
    assert only_start.json()["start_time"] == shown

    # The zone is dropped, not applied: 12:15 in any zone is not after 12:30.
    backwards = member.patch(path, json={"start_time": "12:30", "end_time": sent})
    assert backwards.status_code == 422, backwards.text
    assert backwards.json()["error"]["details"]["fields"][0] == {
        "field": "end_time",
        "problem": "The end time must be after the start time.",
    }


def test_a_time_log_cannot_be_changed_to_a_span_of_no_time(
    app: FastAPI, lead: Api, people: dict[str, User]
) -> None:
    member = signed_in(app, people["member"])
    item = task(lead, "Print flyers")
    url = f"/issues/{item['key']}/time-logs"
    log = member.post(url, json={"start_time": "09:00", "end_time": "10:00"}).json()
    path = f"/projects/MKT/time-logs/{log['id']}"
    for change in (
        {"end_time": "09:00:10"},  # ten seconds: no whole minute
        {"end_time": "09:00:59"},
        {"start_time": "09:59:30"},
        {"start_time": "09:00", "end_time": "09:00:29"},
        {"end_time": 32401.5},  # 09:00:01.5 as seconds since midnight
    ):
        refused = member.patch(path, json=change)
        assert refused.status_code == 422, (change, refused.text)
        assert refused.json()["error"]["details"]["fields"] == [
            {"field": "end_time", "problem": "The end time must be after the start time."}
        ], change
        assert member.post(url, json={"start_time": "09:00", **change}).status_code == 422, change
    kept = member.get(url).json()["items"][0]
    assert (kept["start_time"], kept["end_time"], kept["hours"]) == ("09:00", "10:00", 1.0)
    # One minute is the shortest span: 0.02 h.
    short = member.patch(path, json={"end_time": "09:01"})
    assert short.status_code == 200 and short.json()["hours"] == 0.02


def test_hours_from_a_hundredth_to_24_are_taken_and_the_message_says_so(
    app: FastAPI, lead: Api, people: dict[str, User]
) -> None:
    member = signed_in(app, people["member"])
    item = task(lead, "Print flyers")
    url = f"/issues/{item['key']}/time-logs"
    for sent, kept in ((0.01, 0.01), (0.006, 0.01), (0.1, 0.1), (0.33, 0.33), (24, 24.0)):
        log = member.post(url, json={"hours": sent, "log_date": str(TODAY - timedelta(days=1))})
        assert log.status_code == 201, (sent, log.text)
        assert log.json()["hours"] == kept
        assert member.delete(f"/projects/MKT/time-logs/{log.json()['id']}").status_code == 204
    kept_log = member.post(url, json={"hours": 2}).json()
    cell = {"log_date": str(TODAY - timedelta(days=2))}
    # Less than half a hundredth rounds to no time at all: the one case the message is for.
    for refused in (
        member.post(url, json={"hours": 0.004}),
        member.patch(f"/projects/MKT/time-logs/{kept_log['id']}", json={"hours": 0.004}),
        member.put(f"{url}/day", json={**cell, "hours": 0.004}),
    ):
        assert refused.status_code == 422, refused.text
        assert refused.json()["error"]["details"]["fields"] == [
            {"field": "hours", "problem": "Enter between 0.01 and 24 hours."}
        ]
    # Nothing and more than a day are refused before that, by the request's own limits.
    for hours in (0, -1, 24.01, 30):
        outside = member.post(url, json={"hours": hours})
        assert outside.status_code == 422, hours
        assert outside.json()["error"]["details"]["fields"][0]["field"] == "hours"
    assert member.get(url).json()["total_hours"] == 2.0


def test_a_status_change_locks_the_project_before_the_item(
    app: FastAPI, lead: Api, db: Session
) -> None:
    """The same order as a board move, so the two can never wait on each other."""
    from sqlalchemy import event

    item = task(lead, "Weekly report", recurrence={"unit": "week", "interval": 1})
    locked: list[str] = []

    def watch(_conn: Any, _cursor: Any, statement: str, *_rest: Any) -> None:
        if "FOR UPDATE" in statement:
            locked.append(statement.split("FROM ")[1].split()[0])

    engine = app.state.db.engine
    event.listen(engine, "before_cursor_execute", watch)
    try:
        done = lead.patch(f"/issues/{item['key']}", json={"status_id": status_id(db, "Done")})
        assert done.status_code == 200
        assert locked[:2] == ["projects", "issues"]
        locked.clear()
        assert lead.patch(f"/issues/{item['key']}", json={"priority": 1}).status_code == 200
        assert locked == ["issues"]  # other edits leave the project alone
    finally:
        event.remove(engine, "before_cursor_execute", watch)


def test_finishing_a_repeating_task_creates_the_next_one(lead: Api, db: Session) -> None:
    done = status_id(db, "Done")
    item = task(
        lead,
        "Weekly report",
        start_date=str(TODAY),
        due_date=str(TODAY + timedelta(days=1)),
        recurrence={"unit": "week", "interval": 1, "remaining": 2},
    )
    assert item["recurrence"] == {"unit": "week", "interval": 1, "remaining": 2}
    finished = lead.patch(f"/issues/{item['key']}", json={"status_id": done})
    assert finished.status_code == 200
    issues = db.scalars(select(Issue).where(Issue.title == "Weekly report").order_by(Issue.number))
    first, second = issues.all()
    # The finished item says where its next copy went (the item page and board show it).
    assert finished.json()["next_occurrence"] == {
        "key": f"MKT-{second.number}",
        "due_date": str(TODAY + timedelta(days=8)),
        "start_date": str(TODAY + timedelta(days=7)),
        "status": "To Do",
    }
    copy = lead.get(f"/issues/MKT-{second.number}").json()
    assert copy["next_occurrence"] is None and copy["repeat_of"] == item["key"]
    board = lead.get("/projects/MKT/board").json()["issues"]
    assert {i["key"]: i["repeat_of"] for i in board}[f"MKT-{second.number}"] == item["key"]
    assert first.recurrence is None
    assert second.due_date == TODAY + timedelta(days=8)
    assert second.recurrence == {"unit": "week", "interval": 1, "remaining": 1}
    # The last repeat ends the series.
    assert lead.patch(f"/issues/MKT-{second.number}", json={"status_id": done}).status_code == 200
    db.expire_all()
    third = db.scalars(
        select(Issue).where(Issue.title == "Weekly report").order_by(Issue.number.desc())
    ).first()
    assert third.number == second.number + 1
    assert third.recurrence is None
    # A task that does not repeat creates nothing when finished (here via the board).
    one_off = task(lead, "One-off")
    moved = lead.post(f"/issues/{one_off['key']}/move", json={"status_id": done})
    assert moved.json()["next_occurrence"] is None


def test_followers_hear_about_status_changes(
    app: FastAPI, lead: Api, db: Session, people: dict[str, User]
) -> None:
    member = signed_in(app, people["member"])
    item = task(lead, "Book the hall")
    followed = member.post(f"/issues/{item['key']}/follow")
    assert followed.status_code == 200
    assert followed.json()["is_following"] is True
    assert [f["display_name"] for f in lead.get(f"/issues/{item['key']}").json()["followers"]] == [
        "Bikash Member"
    ]
    lead.patch(f"/issues/{item['key']}", json={"status_id": status_id(db, "In Progress")})
    kinds = db.scalars(
        select(Notification.kind).where(Notification.user_id == people["member"].id)
    ).all()
    assert kinds == ["status_changed"]
    assert member.delete(f"/issues/{item['key']}/follow").json()["is_following"] is False


def test_home_and_documents(app: FastAPI, lead: Api, people: dict[str, User]) -> None:
    item = task(
        lead,
        "Overdue thing",
        assignee_id=str(people["lead"].id),
        due_date=str(TODAY - timedelta(days=2)),
    )
    lead.post(f"/issues/{item['key']}/time-logs", json={"hours": 3, "log_date": str(TODAY)})
    home = lead.get("/home").json()
    assert home["counts"]["open"] == 1
    assert home["counts"]["overdue"] == 1
    assert home["counts"]["pending_approvals"] == 1
    assert home["my_tasks"][0]["key"] == item["key"]
    assert home["week"]["total"] == 3
    assert [p["key"] for p in home["projects"]] == ["MKT"]
    assert home["recent"][0]["issue"]["key"] == item["key"]
    # Charts: eight weeks of flow and hours, and each project's work by status group.
    weekly = home["trends"]["weekly"]
    assert len(weekly) == 8 and weekly[-1]["week"] <= str(TODAY)
    assert weekly[-1]["created"] >= 1 and weekly[-1]["hours"] == 3
    assert sum(w["hours"] for w in weekly) == 3
    mkt = next(p for p in home["trends"]["by_project"] if p["key"] == "MKT")
    assert mkt["overdue"] == 1 and mkt["hours_30_days"] == 3
    assert mkt["todo"] + mkt["in_progress"] >= 1
    stats = lead.get("/projects/MKT/stats").json()
    assert len(stats["weekly"]) == 8 and stats["weekly"][-1]["hours"] == 3
    assert lead.get("/projects/MKT/documents").json() == []


def test_people_see_nothing_from_projects_they_are_not_in(
    app: FastAPI, lead: Api, db: Session, people: dict[str, User]
) -> None:
    """Canary: a marker in MKT must not reach an outsider through any signed-in route."""
    marker = "CANARY-7391"
    item = task(lead, f"{marker} task", assignee_id=str(people["lead"].id), due_date=str(TODAY))
    lead.post(f"/issues/{item['key']}/time-logs", json={"hours": 2, "note": marker})
    lead.post("/projects/MKT/phases", json={"name": marker, "end_date": str(TODAY)})
    lead.post("/projects/MKT/pages", json={"title": marker, "body_md": marker})
    outsider = signed_in(app, people["outsider"])
    for path in (
        "/home",
        f"/timesheet?week={TODAY}",
        "/approvals",
        "/approvals?state=approved",
        "/project-groups",
        "/projects",
        "/my-work",
        f"/search?q={marker}",
        "/notifications",
    ):
        response = outsider.get(path)
        assert response.status_code == 200, f"{path}: {response.text}"
        assert marker not in response.text, path
    assert error_code(outsider.get("/projects/MKT/outline")) == "not_found"
    assert marker in lead.get("/home").text
    # The cross-project reports show project and people names, so those are the markers there.
    for path in ("/reports/projects", "/reports/time"):
        response = outsider.get(path)
        assert response.status_code == 200, f"{path}: {response.text}"
        for hidden in ("MKT", "Asha Lead"):
            assert hidden not in response.text, path
        assert "MKT" in lead.get(path).text, path
    assert error_code(outsider.get("/projects/MKT/reports/status")) == "not_found"
    assert error_code(outsider.get("/reports/time?project=MKT")) == "not_found"
