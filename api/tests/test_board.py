"""The board and card moves (architecture.md 8)."""

from __future__ import annotations

from concurrent.futures import ThreadPoolExecutor
from datetime import UTC, datetime, timedelta

import pytest
from fastapi import FastAPI
from sqlalchemy import select, update
from sqlalchemy.orm import Session

from app.models import Issue, IssueEvent, Project, User
from tests.helpers import Api, make_project, make_user, signed_in


@pytest.fixture
def api(app: FastAPI, db: Session) -> Api:
    member = make_user(db, "member@example.com")
    make_project(db, "MKT", {member: "member"})
    make_project(db, "OPS", {member: "member"})
    return signed_in(app, member)


def _statuses(api: Api) -> dict[str, str]:
    return {s["name"]: s["id"] for s in api.get("/projects/MKT/statuses").json()}


def _new(api: Api, title: str, project: str = "MKT") -> dict:
    return api.post(f"/projects/{project}/issues", json={"title": title}).json()


def _column(board: dict, name: str) -> list[str]:
    titles = {i["id"]: i["title"] for i in board["issues"]}
    column = next(c for c in board["columns"] if c["name"] == name)
    return [titles[i] for i in column["issue_ids"]]


def test_board_columns_follow_status_order_and_rank(api: Api) -> None:
    for title in ("A", "B", "C"):
        _new(api, title)
    board = api.get("/projects/MKT/board").json()
    assert [c["name"] for c in board["columns"]] == ["To Do", "In Progress", "Done"]
    assert _column(board, "To Do") == ["A", "B", "C"]
    assert board["columns"][0]["total"] == 3


def test_moves_reorder_and_change_status(api: Api, db: Session) -> None:
    a, b, c = (_new(api, t) for t in ("A", "B", "C"))
    statuses = _statuses(api)
    # C to the top of To Do: before A. A rank-only move adds no history.
    assert (
        api.post(
            f"/issues/{c['key']}/move", json={"status_id": statuses["To Do"], "before_id": a["id"]}
        ).status_code
        == 200
    )
    assert _column(api.get("/projects/MKT/board").json(), "To Do") == ["C", "A", "B"]
    assert db.scalar(select(IssueEvent.id).where(IssueEvent.kind == "field_changed")) is None
    # A into In Progress (an empty column), then B after it.
    api.post(f"/issues/{a['key']}/move", json={"status_id": statuses["In Progress"]})
    api.post(
        f"/issues/{b['key']}/move", json={"status_id": statuses["In Progress"], "after_id": a["id"]}
    )
    board = api.get("/projects/MKT/board").json()
    assert _column(board, "To Do") == ["C"]
    assert _column(board, "In Progress") == ["A", "B"]
    history = api.get(f"/issues/{a['key']}/history").json()
    assert history[-1]["field"] == "status" and history[-1]["new"]["name"] == "In Progress"
    # Between two cards.
    api.post(
        f"/issues/{c['key']}/move",
        json={"status_id": statuses["In Progress"], "after_id": a["id"], "before_id": b["id"]},
    )
    assert _column(api.get("/projects/MKT/board").json(), "In Progress") == ["A", "C", "B"]


def test_neighbours_must_be_in_the_same_project(api: Api) -> None:
    mine = _new(api, "Mine")
    other = _new(api, "Elsewhere", "OPS")
    statuses = _statuses(api)
    for field in ("after_id", "before_id"):
        response = api.post(
            f"/issues/{mine['key']}/move", json={"status_id": statuses["Done"], field: other["id"]}
        )
        assert response.status_code == 422, field
    ops_status = api.get("/projects/OPS/statuses").json()[0]["id"]
    assert (
        api.post(f"/issues/{mine['key']}/move", json={"status_id": ops_status}).status_code == 422
    )


def test_done_cards_leave_the_board_after_the_window(api: Api, db: Session) -> None:
    old, fresh = _new(api, "Old"), _new(api, "Fresh")
    done = _statuses(api)["Done"]
    api.post(f"/issues/{old['key']}/move", json={"status_id": done})
    api.post(f"/issues/{fresh['key']}/move", json={"status_id": done})
    db.execute(
        update(Issue)
        .where(Issue.id == old["id"])
        .values(resolved_at=datetime.now(UTC) - timedelta(days=15))
    )
    db.commit()
    assert _column(api.get("/projects/MKT/board").json(), "Done") == ["Fresh"]


def test_unchanged_board_answers_304(api: Api) -> None:
    _new(api, "A")
    first = api.get("/projects/MKT/board")
    etag = first.headers["etag"]
    again = api.get("/projects/MKT/board", headers={"If-None-Match": etag})
    assert again.status_code == 304
    _new(api, "B")
    assert api.get("/projects/MKT/board", headers={"If-None-Match": etag}).status_code == 200


def test_status_changed_on_the_item_page_moves_the_card_and_the_etag(api: Api) -> None:
    """Reported: To Do -> In Progress -> Done from the item's page, card stayed in To Do."""
    statuses = _statuses(api)
    issue = _new(api, "Fix login")
    etag = api.get("/projects/MKT/board").headers["etag"]
    for name in ("In Progress", "Done"):
        moved = api.patch(f"/issues/{issue['key']}", json={"status_id": statuses[name]})
        assert moved.status_code == 200
        board = api.get("/projects/MKT/board", headers={"If-None-Match": etag})
        assert board.status_code == 200, f"board still cached after moving to {name}"
        assert _column(board.json(), name) == ["Fix login"]
        assert _column(board.json(), "To Do") == []
        etag = board.headers["etag"]


def test_column_limit_reports_the_total(api: Api) -> None:
    for i in range(5):
        _new(api, f"Card {i}")
    board = api.get("/projects/MKT/board", params={"column_limit": 2}).json()
    todo = board["columns"][0]
    assert len(todo["issue_ids"]) == 2 and todo["total"] == 5


def test_concurrent_moves_keep_a_total_order(app: FastAPI, db: Session, api: Api) -> None:
    cards = [_new(api, f"Card {i}") for i in range(8)]
    statuses = _statuses(api)
    first = cards[0]
    member = db.scalar(select(User).where(User.email == "member@example.com"))
    assert member is not None
    clients = [signed_in(app, member) for _ in range(4)]

    def move(index: int) -> int:
        card = cards[index + 1]
        return (
            clients[index % 4]
            .post(
                f"/issues/{card['key']}/move",
                json={"status_id": statuses["In Progress"], "after_id": first["id"]},
            )
            .status_code
        )

    with ThreadPoolExecutor(max_workers=4) as pool:
        codes = list(pool.map(move, range(7)))
    assert all(code in (200, 409) for code in codes), codes
    ranks = db.scalars(
        select(Issue.rank).join(Project).where(Project.key == "MKT").order_by(Issue.rank)
    ).all()
    assert len(set(ranks)) == len(ranks) == 8
