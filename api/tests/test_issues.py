"""Issues: create, edit by field with conflicts, history, body-ID checks, lists (Phase 2)."""

from __future__ import annotations

from dataclasses import dataclass

import pytest
from fastapi import FastAPI
from sqlalchemy import select
from sqlalchemy.orm import Session

from app.models import Label, Notification, Sprint, User
from tests.helpers import Api, error_code, make_project, make_user, signed_in, statuses


@dataclass
class Team:
    lead: User
    member: User
    other: User
    lead_api: Api
    member_api: Api


@pytest.fixture
def team(app: FastAPI, db: Session) -> Team:
    lead = make_user(db, "lead@example.com", "Lena Lead")
    member = make_user(db, "member@example.com", "Mohan Member")
    other = make_user(db, "other@example.com", "Ola Other")
    make_project(db, "MKT", {lead: "admin", member: "member"})
    make_project(db, "OPS", {lead: "admin", other: "member"})
    return Team(lead, member, other, signed_in(app, lead), signed_in(app, member))


def create(api: Api, project: str = "MKT", **fields: object) -> dict:
    response = api.post(f"/projects/{project}/issues", json={"title": "Print flyers", **fields})
    assert response.status_code == 201, response.text
    return response.json()


def test_create_numbers_ranks_and_defaults(team: Team) -> None:
    first = create(team.member_api)
    second = create(team.member_api, title="  Book   the hall ")
    assert first["key"] == "MKT-1" and second["key"] == "MKT-2"
    assert second["title"] == "Book the hall"
    assert first["status"]["name"] == "To Do"
    assert first["priority"] == 3 and first["type"] == "task"
    assert first["rank"] < second["rank"]  # new items go to the bottom
    assert first["reporter"]["display_name"] == "Mohan Member"


def test_templates_set_the_type_and_text(team: Team) -> None:
    templates = team.member_api.get("/templates", params={"project": "MKT"}).json()
    keys = [t["key"] for t in templates]
    assert keys[:4] == ["request", "bug", "content", "blank"]
    assert "use_case" not in keys
    assert "use_case" in [t["key"] for t in team.member_api.get("/templates?project=FEED").json()]
    bug = next(t for t in templates if t["key"] == "bug")
    issue = create(team.member_api, template_key="bug", description_md=bug["body"])
    assert issue["type"] == "bug"
    assert issue["template_key"] == "bug"
    assert "<strong>What happened?</strong>" in issue["description_html"]


def test_title_is_required(team: Team) -> None:
    response = team.member_api.post("/projects/MKT/issues", json={"title": "   "})
    assert response.status_code == 422
    assert response.json()["error"]["details"]["fields"][0]["field"] == "title"


def test_patch_records_history_with_snapshots(team: Team, db: Session) -> None:
    issue = create(team.member_api)
    done = statuses(db, _project(db, "MKT"))["Done"]
    label = Label(project_id=_project(db, "MKT").id, name="Print")
    db.add(label)
    db.commit()
    response = team.member_api.patch(
        f"/issues/{issue['key']}",
        json={
            "status_id": str(done.id),
            "priority": 1,
            "assignee_id": str(team.lead.id),
            "due_date": "2026-12-24",
            "label_ids": [str(label.id)],
        },
    )
    assert response.status_code == 200, response.text
    body = response.json()
    assert body["status"]["category"] == "done" and body["resolved_at"]
    assert body["assignee"]["display_name"] == "Lena Lead" and body["assignee"]["is_member"]
    assert [lbl["name"] for lbl in body["labels"]] == ["Print"]
    events = team.member_api.get(f"/issues/{issue['key']}/history").json()
    assert events[0]["kind"] == "created"
    changed = {e["field"]: e for e in events if e["kind"] == "field_changed"}
    assert (
        changed["status"]["old"]["name"] == "To Do" and changed["status"]["new"]["name"] == "Done"
    )
    assert changed["assignee"]["new"]["name"] == "Lena Lead"
    assert changed["labels"]["new"] == ["Print"]
    assert changed["due_date"]["new"] == "2026-12-24"
    assert changed["priority"] == {**changed["priority"], "old": 3, "new": 1}
    # Moving out of Done clears the resolved time.
    todo = statuses(db, _project(db, "MKT"))["To Do"]
    again = team.member_api.patch(f"/issues/{issue['key']}", json={"status_id": str(todo.id)})
    assert again.json()["resolved_at"] is None


def test_title_conflict_keeps_other_changes(team: Team) -> None:
    issue = create(team.member_api, title="Original")
    # Someone else renames it first.
    team.lead_api.patch(f"/issues/{issue['key']}", json={"title": "Renamed by lead"})
    response = team.member_api.patch(
        f"/issues/{issue['key']}",
        json={"title": "My new title", "title_base": "Original", "priority": 2},
    )
    assert response.status_code == 409
    error = response.json()["error"]
    assert error["code"] == "edit_conflict"
    assert error["details"]["conflicts"] == {"title": "Renamed by lead"}
    assert error["details"]["issue"]["priority"] == 2  # the other field was saved
    assert error["details"]["issue"]["title"] == "Renamed by lead"
    # Typing the same text as the other person is not a conflict.
    same = team.member_api.patch(
        f"/issues/{issue['key']}", json={"title": "Renamed by lead", "title_base": "Original"}
    )
    assert same.status_code == 200


def test_description_conflict_uses_the_hash(team: Team) -> None:
    issue = create(team.member_api, description_md="first text")
    base = issue["description_hash"]
    team.lead_api.patch(f"/issues/{issue['key']}", json={"description_md": "lead's text"})
    response = team.member_api.patch(
        f"/issues/{issue['key']}", json={"description_md": "my text", "description_base_hash": base}
    )
    assert response.status_code == 409
    conflict = response.json()["error"]["details"]["conflicts"]["description_md"]
    assert conflict["text"] == "lead's text"
    # "Save mine anyway": send again with the current hash.
    forced = team.member_api.patch(
        f"/issues/{issue['key']}",
        json={"description_md": "my text", "description_base_hash": conflict["hash"]},
    )
    assert forced.status_code == 200 and forced.json()["description_md"] == "my text"


def _project(db: Session, key: str):
    from app.models import Project

    return db.scalar(select(Project).where(Project.key == key))


def test_ids_from_another_project_are_refused(team: Team, db: Session) -> None:
    """Every body field that holds an ID, filled from another project (architecture.md 4.1)."""
    issue = create(team.member_api)
    ops = _project(db, "OPS")
    ops_status = statuses(db, ops)["Done"]
    ops_label = Label(project_id=ops.id, name="Elsewhere")
    ops_sprint = Sprint(project_id=ops.id, name="Ops sprint")
    db.add_all([ops_label, ops_sprint])
    db.commit()
    ops_issue = create(team.lead_api, "OPS", type="epic", title="Ops epic")
    bad_fields = {
        "status_id": str(ops_status.id),
        "label_ids": [str(ops_label.id)],
        "sprint_id": str(ops_sprint.id),
        "parent_id": ops_issue["id"],
        "assignee_id": str(team.other.id),  # a member of OPS only
    }
    for field, value in bad_fields.items():
        patch = team.member_api.patch(f"/issues/{issue['key']}", json={field: value})
        assert patch.status_code in (404, 422), f"PATCH {field}: {patch.status_code}"
        post = team.member_api.post("/projects/MKT/issues", json={"title": "x", field: value})
        assert post.status_code in (404, 422), f"POST {field}: {post.status_code}"
    delete = team.lead_api.delete(
        f"/projects/MKT/statuses/{statuses(db, _project(db, 'MKT'))['In Progress'].id}",
        params={"move_to": str(ops_status.id)},
    )
    assert delete.status_code in (204, 404, 422)  # no items use it, so nothing moves


def test_epics_hold_items_one_level_deep(team: Team) -> None:
    epic = create(team.member_api, title="Launch", type="epic")
    child = create(team.member_api, title="Poster", parent_id=epic["id"])
    assert child["parent"]["key"] == epic["key"]
    detail = team.member_api.get(f"/issues/{epic['key']}").json()
    assert [c["key"] for c in detail["children"]] == [child["key"]]
    nested = team.member_api.post(
        "/projects/MKT/issues", json={"title": "x", "type": "epic", "parent_id": epic["id"]}
    )
    assert nested.status_code == 422
    not_epic = team.member_api.post(
        "/projects/MKT/issues", json={"title": "x", "parent_id": child["id"]}
    )
    assert not_epic.status_code == 422
    change = team.member_api.patch(f"/issues/{epic['key']}", json={"type": "task"})
    assert change.status_code == 422


def test_hide_and_restore(team: Team) -> None:
    issue = create(team.member_api)
    hidden = team.lead_api.delete(f"/issues/{issue['key']}")
    assert hidden.status_code == 200
    assert hidden.json()["deleted_by"]["display_name"] == "Lena Lead"
    assert team.member_api.get(f"/issues/{issue['key']}").json()["deleted_at"]
    edit = team.member_api.patch(f"/issues/{issue['key']}", json={"priority": 1})
    assert edit.status_code == 409
    assert team.member_api.get("/projects/MKT/issues").json()["items"] == []
    assert team.lead_api.post(f"/issues/{issue['key']}/restore").status_code == 200
    kinds = [e["kind"] for e in team.member_api.get(f"/issues/{issue['key']}/history").json()]
    assert kinds == ["created", "deleted", "restored"]


def test_lists_filter_sort_and_page(team: Team, db: Session) -> None:
    for number in range(7):
        create(team.member_api, title=f"Item {number}", priority=(number % 5) + 1)
    create(team.member_api, title="Mine", assignee_id=str(team.member.id), due_date="2026-12-10")
    api = team.member_api
    mine = api.get("/projects/MKT/issues", params={"assignee": "me"}).json()["items"]
    assert [i["title"] for i in mine] == ["Mine"]
    due = api.get("/projects/MKT/issues", params={"due_from": "2026-12-01", "due_to": "2026-12-31"})
    assert [i["title"] for i in due.json()["items"]] == ["Mine"]
    urgent = api.get("/projects/MKT/issues", params={"priority": [1]}).json()["items"]
    assert {i["priority"] for i in urgent} == {1}

    seen: list[str] = []
    cursor = None
    while True:
        params: dict[str, object] = {"sort": "priority", "limit": 3}
        if cursor:
            params["cursor"] = cursor
        page = api.get("/projects/MKT/issues", params=params).json()
        seen.extend(i["key"] for i in page["items"])
        cursor = page["next_cursor"]
        if not cursor:
            break
    assert len(seen) == 8 and len(set(seen)) == 8
    priorities = [
        i["priority"]
        for i in api.get("/projects/MKT/issues?sort=priority&limit=50").json()["items"]
    ]
    assert priorities == sorted(priorities)
    bad = api.get("/projects/MKT/issues", params={"sort": "nonsense"})
    assert bad.status_code == 422


def test_assigning_notifies_the_assignee_but_never_the_actor(team: Team, db: Session) -> None:
    issue = create(team.member_api, assignee_id=str(team.member.id))
    assert db.scalar(select(Notification.id)) is None  # assigned themselves
    team.member_api.patch(f"/issues/{issue['key']}", json={"assignee_id": str(team.lead.id)})
    rows = db.scalars(select(Notification)).all()
    assert [(n.user_id, n.kind, n.email_state) for n in rows] == [
        (team.lead.id, "assigned", "skipped")
    ]
    assert rows[0].payload["issue_key"] == issue["key"]


def test_mentions_in_the_description_notify_members_only(team: Team, db: Session) -> None:
    text = f"Please check @[Lena](user:{team.lead.id}) and @[Ola](user:{team.other.id})"
    issue = create(team.member_api, description_md=text)
    assert '<span class="mention"' in issue["description_html"]
    assert "@Lena Lead" in issue["description_html"]  # the current name, not the stored one
    recipients = {n.user_id for n in db.scalars(select(Notification))}
    assert recipients == {team.lead.id}  # Ola is not a member of MKT
    assert error_code(team.member_api.get("/issues/MKT-99")) == "not_found"


def test_concurrent_creates_get_distinct_numbers(team: Team, app: FastAPI, db: Session) -> None:
    """Each request waits for the project-row lock and re-reads the counter (M23)."""
    from concurrent.futures import ThreadPoolExecutor

    apis = [signed_in(app, team.member) for _ in range(6)]
    with ThreadPoolExecutor(max_workers=6) as pool:
        results = list(
            pool.map(lambda api: api.post("/projects/MKT/issues", json={"title": "Race"}), apis)
        )
    assert [r.status_code for r in results] == [201] * 6
    numbers = sorted(r.json()["number"] for r in results)
    assert numbers == [1, 2, 3, 4, 5, 6]
    ranks = [r.json()["rank"] for r in sorted(results, key=lambda r: r.json()["number"])]
    assert ranks == sorted(ranks) and len(set(ranks)) == 6
