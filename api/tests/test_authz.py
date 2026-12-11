"""The policy layer: route walk and the permission matrix generated from the registry (4.1, G3),
plus requester (portal-only) accounts."""

from __future__ import annotations

import re
import uuid
from dataclasses import dataclass
from datetime import UTC, date, datetime
from typing import Any

import pytest
from fastapi import FastAPI
from sqlalchemy import select, update
from sqlalchemy.orm import Session

from app.authz.registry import ACTIONS, PORTAL_RESOURCES, PROJECT_RESOURCES, Action
from app.core.session import PUBLIC_PATHS
from app.models import (
    Attachment,
    CalendarEvent,
    Comment,
    CustomField,
    Issue,
    Label,
    Meeting,
    Page,
    Phase,
    Project,
    ProjectMember,
    RequestType,
    Sprint,
    TaskList,
    TimeLog,
    User,
    WorkflowRule,
)
from tests.helpers import Api, RouteInfo, iter_routes, make_project, make_user, signed_in, statuses


def route_action(route: RouteInfo) -> Action | None:
    for dependency in route.dependant.dependencies:
        action = getattr(dependency.call, "planwise_action", None)
        if action is not None:
            return action
    return None


def api_routes(app: FastAPI) -> list[RouteInfo]:
    return [r for r in iter_routes(app) if r.path.startswith("/api/v1/")]


def test_every_route_declares_an_action_or_is_public(app: FastAPI) -> None:
    public = set()
    for route in api_routes(app):
        action = route_action(route)
        if action is None:
            public.add(route.path)
        else:
            assert action.name in ACTIONS
    assert public == set(PUBLIC_PATHS), "routes without a policy action must be the public ones"


def test_every_write_route_uses_a_write_action(app: FastAPI) -> None:
    for route in api_routes(app):
        action = route_action(route)
        if action is None:
            continue
        unsafe = bool(route.methods - {"GET", "HEAD"})
        assert action.write == unsafe, f"{route.methods} {route.path} uses {action.name}"


@dataclass
class World:
    outsider: Api
    viewer: Api
    member: Api
    requester: Api
    params: dict[str, str]


@pytest.fixture
def world(app: FastAPI, db: Session) -> World:
    outsider = make_user(db, "out@example.com")
    viewer = make_user(db, "viewer@example.com")
    member = make_user(db, "member@example.com")
    requester = make_user(db, "asker@example.com", account_type="requester")
    project = make_project(db, "PRJ", {viewer: "viewer", member: "member"})
    todo = statuses(db, project)["To Do"]
    issue = Issue(
        project_id=project.id,
        number=1,
        title="First",
        status_id=todo.id,
        reporter_id=member.id,
        rank="a0",
    )
    label = Label(project_id=project.id, name="Urgent")
    sprint = Sprint(project_id=project.id, name="Sprint 1")
    db.add_all([issue, label, sprint])
    db.flush()
    comment = Comment(issue_id=issue.id, author_id=member.id, body_md="hello")
    db.add(comment)
    db.flush()
    attachment = Attachment(
        project_id=project.id,
        issue_id=issue.id,
        state="attached",
        uploaded_by=member.id,
        filename="a.txt",
        storage_key="missing/a",
        mime_type="text/plain",
        size_bytes=1,
        sha256="x",
    )
    phase = Phase(project_id=project.id, name="Plan")
    task_list = TaskList(project_id=project.id, name="Research")
    time_log = TimeLog(
        project_id=project.id,
        issue_id=issue.id,
        user_id=member.id,
        log_date=date(2026, 12, 1),
        hours=2,
    )
    page = Page(project_id=project.id, title="Notes", body_md="hello")
    field = CustomField(project_id=project.id, name="Region")
    rule = WorkflowRule(
        project_id=project.id, name="Tell the lead", trigger="created", action="set_priority",
        action_priority=2,
    )  # fmt: skip
    meeting = Meeting(
        project_id=project.id,
        created_by=member.id,
        title="Weekly sync",
        held_on=date(2026, 12, 1),
        source="upload",
        consent_at=datetime.now(UTC),
    )
    event = CalendarEvent(
        project_id=project.id, created_by=member.id, title="Launch", on_date=date(2026, 12, 1)
    )
    request_type = RequestType(project_id=project.id, name="Access")
    db.add_all(
        [attachment, phase, task_list, time_log, page, field, rule, meeting, event, request_type]
    )
    db.commit()
    params = {
        "key": "PRJ",
        "issue_key": "PRJ-1",
        "comment_id": str(comment.id),
        "attachment_id": str(attachment.id),
        "status_id": str(todo.id),
        "label_id": str(label.id),
        "sprint_id": str(sprint.id),
        "user_id": str(member.id),
        "phase_id": str(phase.id),
        "task_list_id": str(task_list.id),
        "time_log_id": str(time_log.id),
        "page_id": str(page.id),
        "field_id": str(field.id),
        "rule_id": str(rule.id),
        "meeting_id": str(meeting.id),
        "event_id": str(event.id),
        "seq": "0",
        "request_type_id": str(request_type.id),
    }
    return World(
        signed_in(app, outsider),
        signed_in(app, viewer),
        signed_in(app, member),
        signed_in(app, requester),
        params,
    )


def fill(path: str, params: dict[str, str]) -> str:
    def replace(match: re.Match[str]) -> str:
        return params.get(match.group(1), str(uuid.uuid4()))

    return re.sub(r"\{(\w+)\}", replace, path).removeprefix("/api/v1")


def project_routes(app: FastAPI) -> list[tuple[str, str, Action]]:
    result = []
    for route in api_routes(app):
        action = route_action(route)
        if action is None or action.resource not in PROJECT_RESOURCES:
            continue
        for method in sorted(route.methods - {"HEAD"}):
            result.append((method, route.path, action))
    return result


def _call(api: Api, method: str, path: str) -> Any:
    kwargs: dict[str, Any] = {} if method in ("GET", "DELETE") else {"json": {}}
    return api.request(method, path, **kwargs)


def test_non_members_get_404_on_every_project_route(app: FastAPI, world: World) -> None:
    routes = project_routes(app)
    assert routes, "expected project-scoped routes"
    for method, path, _action in routes:
        response = _call(world.outsider, method, fill(path, world.params))
        assert response.status_code == 404, f"{method} {path}: {response.status_code}"
        assert response.json()["error"]["code"] == "not_found"


def test_viewers_cannot_write_and_members_cannot_administer(app: FastAPI, world: World) -> None:
    for method, path, action in project_routes(app):
        url = fill(path, world.params)
        if action.write:
            response = _call(world.viewer, method, url)
            assert response.status_code == 403, f"viewer {method} {path}: {response.status_code}"
        if action.min_role == "admin":
            response = _call(world.member, method, url)
            assert response.status_code == 403, f"member {method} {path}: {response.status_code}"


def test_viewers_can_read(app: FastAPI, world: World) -> None:
    for method, path, action in project_routes(app):
        if action.write or action.min_role != "viewer":
            continue
        response = _call(world.viewer, method, fill(path, world.params))
        assert response.status_code not in (401, 403, 404), f"{method} {path}: {response.text}"


def test_meetings_and_ai_need_the_capability_as_well_as_the_role(
    app: FastAPI, db: Session, world: World
) -> None:
    """A member, and even a project admin, is refused until a global admin names them."""
    lead = make_user(db, "lead@example.com")
    project_id = db.scalars(select(Project.id).where(Project.key == "PRJ")).one()
    db.add(ProjectMember(project_id=project_id, user_id=lead.id, role="admin"))
    db.commit()
    lead_api = signed_in(app, lead)
    gated = [(m, p, a) for m, p, a in project_routes(app) if a.capability == "ai"]
    assert len(gated) >= 12
    for method, path, _action in gated:
        url = fill(path, world.params)
        for api in (world.member, lead_api):
            response = _call(api, method, url)
            assert response.status_code == 403, f"{method} {path}: {response.status_code}"
    db.execute(update(User).where(User.id == lead.id).values(ai_access=True))
    db.commit()
    assert signed_in(app, lead).get("/projects/PRJ/meetings").status_code == 200


def test_global_admin_routes_refuse_everyone_else(app: FastAPI, world: World) -> None:
    for route in api_routes(app):
        action = route_action(route)
        if action is None or action.resource != "global_admin":
            continue
        for method in route.methods - {"HEAD"}:
            response = _call(world.member, method, fill(route.path, world.params))
            assert response.status_code == 403, f"{method} {route.path}"


def all_routes(app: FastAPI) -> list[tuple[str, str, Action]]:
    result = []
    for route in api_routes(app):
        action = route_action(route)
        if action is None:
            continue
        for method in sorted(route.methods - {"HEAD"}):
            result.append((method, route.path, action))
    return result


def test_requesters_only_reach_routes_marked_for_them(app: FastAPI, world: World) -> None:
    refused = [r for r in all_routes(app) if not r[2].allow_requester]
    assert refused
    for method, path, _action in refused:
        response = _call(world.requester, method, fill(path, world.params))
        assert response.status_code == 403, f"{method} {path}: {response.status_code}"
        assert response.json()["error"]["code"] == "forbidden"
    # Every portal route is open to requesters.
    for _method, path, action in all_routes(app):
        if action.resource in PORTAL_RESOURCES:
            assert action.allow_requester, path


def test_portal_tickets_are_hidden_from_everyone_but_their_requester(
    app: FastAPI, world: World
) -> None:
    # PRJ-1 is an ordinary issue, not anyone's ticket: no portal route reveals it.
    for method, path, action in all_routes(app):
        if action.resource != "portal_ticket":
            continue
        for api in (world.member, world.requester):
            response = _call(api, method, fill(path, world.params))
            assert response.status_code == 404, f"{method} {path}: {response.status_code}"
    # The desk is not enabled, so its portal routes are not found either.
    for method, path, action in all_routes(app):
        if action.resource != "portal_desk":
            continue
        response = _call(world.requester, method, fill(path, world.params))
        assert response.status_code == 404, f"{method} {path}: {response.status_code}"


def test_archived_projects_refuse_writes_but_can_be_unarchived(app: FastAPI, db: Session) -> None:
    admin = make_user(db, "admin@example.com", is_admin=True)
    make_project(db, "ARC")
    api = signed_in(app, admin)
    assert api.post("/projects/ARC/archive").status_code == 200
    response = api.patch("/projects/ARC", json={"name": "Renamed"})
    assert response.status_code == 409
    assert response.json()["error"]["code"] == "project_archived"
    assert api.get("/projects/ARC").status_code == 200
    assert api.post("/projects/ARC/unarchive").status_code == 200
    assert api.patch("/projects/ARC", json={"name": "Renamed"}).status_code == 200


def test_global_admins_see_every_project(app: FastAPI, db: Session) -> None:
    admin = make_user(db, "admin@example.com", is_admin=True)
    member = make_user(db, "m@example.com")
    make_project(db, "ONE", {member: "member"})
    make_project(db, "TWO")
    assert {p["key"] for p in signed_in(app, admin).get("/projects").json()} == {"ONE", "TWO"}
    assert {p["key"] for p in signed_in(app, member).get("/projects").json()} == {"ONE"}
