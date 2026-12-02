"""Statuses and labels (architecture.md A9)."""

from __future__ import annotations

from fastapi import FastAPI
from sqlalchemy.orm import Session

from tests.helpers import make_project, make_user, signed_in


def _setup(app: FastAPI, db: Session):
    lead = make_user(db, "lead@example.com")
    make_project(db, "MKT", {lead: "admin"})
    return signed_in(app, lead)


def test_status_lifecycle(app: FastAPI, db: Session) -> None:
    api = _setup(app, db)
    created = api.post("/projects/MKT/statuses", json={"name": "Review", "category": "in_progress"})
    assert created.status_code == 201
    review = created.json()
    assert review["position"] == 3
    duplicate = api.post("/projects/MKT/statuses", json={"name": "review", "category": "todo"})
    assert duplicate.status_code == 409
    renamed = api.patch(f"/projects/MKT/statuses/{review['id']}", json={"name": "In review"})
    assert renamed.json()["name"] == "In review"

    current = api.get("/projects/MKT/statuses").json()
    order = [s["id"] for s in reversed(current)]
    reordered = api.put("/projects/MKT/statuses/order", json={"status_ids": order})
    assert [s["id"] for s in reordered.json()] == order
    assert (
        api.put("/projects/MKT/statuses/order", json={"status_ids": order[:2]}).status_code == 422
    )


def test_every_project_keeps_a_todo_and_a_done_status(app: FastAPI, db: Session) -> None:
    api = _setup(app, db)
    by_name = {s["name"]: s for s in api.get("/projects/MKT/statuses").json()}
    assert api.delete(f"/projects/MKT/statuses/{by_name['Done']['id']}").status_code == 409
    change = api.patch(
        f"/projects/MKT/statuses/{by_name['To Do']['id']}", json={"category": "done"}
    )
    assert change.status_code == 409
    assert api.delete(f"/projects/MKT/statuses/{by_name['In Progress']['id']}").status_code == 204


def test_a_status_in_use_moves_its_items_first(app: FastAPI, db: Session) -> None:
    api = _setup(app, db)
    by_name = {s["name"]: s for s in api.get("/projects/MKT/statuses").json()}
    issue = api.post(
        "/projects/MKT/issues", json={"title": "x", "status_id": by_name["In Progress"]["id"]}
    ).json()
    url = f"/projects/MKT/statuses/{by_name['In Progress']['id']}"
    refused = api.delete(url)
    assert refused.status_code == 409 and refused.json()["error"]["details"]["issue_count"] == 1
    assert api.delete(url, params={"move_to": by_name["Done"]["id"]}).status_code == 204
    moved = api.get(f"/issues/{issue['key']}").json()
    assert moved["status"]["name"] == "Done" and moved["resolved_at"]
    history = api.get(f"/issues/{issue['key']}/history").json()
    assert history[-1]["field"] == "status"


def test_changing_a_category_to_done_resolves_its_items(app: FastAPI, db: Session) -> None:
    api = _setup(app, db)
    by_name = {s["name"]: s for s in api.get("/projects/MKT/statuses").json()}
    issue = api.post(
        "/projects/MKT/issues", json={"title": "x", "status_id": by_name["In Progress"]["id"]}
    ).json()
    api.patch(f"/projects/MKT/statuses/{by_name['In Progress']['id']}", json={"category": "done"})
    assert api.get(f"/issues/{issue['key']}").json()["resolved_at"]


def test_label_lifecycle(app: FastAPI, db: Session) -> None:
    api = _setup(app, db)
    label = api.post("/projects/MKT/labels", json={"name": "Print", "color": "blue"}).json()
    assert api.post("/projects/MKT/labels", json={"name": "PRINT"}).status_code == 409
    assert api.post("/projects/MKT/labels", json={"name": "x", "color": "neon"}).status_code == 422
    issue = api.post("/projects/MKT/issues", json={"title": "x", "label_ids": [label["id"]]}).json()
    listed = api.get("/projects/MKT/labels").json()
    assert listed[0]["issue_count"] == 1
    updated = api.patch(f"/projects/MKT/labels/{label['id']}", json={"color": "green"})
    assert updated.json()["color"] == "green"
    assert api.delete(f"/projects/MKT/labels/{label['id']}").status_code == 204
    assert api.get(f"/issues/{issue['key']}").json()["labels"] == []
