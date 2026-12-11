"""Search, My Work, calendar and saved filters (architecture.md 7, G9)."""

from __future__ import annotations

from datetime import UTC, date, datetime, timedelta

import pytest
from fastapi import FastAPI
from sqlalchemy import select, update
from sqlalchemy.orm import Session

from app.models import Issue, User
from tests.helpers import Api, make_project, make_user, signed_in


@pytest.fixture
def api(app: FastAPI, db: Session) -> Api:
    member = make_user(db, "member@example.com", "Mina")
    other = make_user(db, "other@example.com")
    make_project(db, "MKT", {member: "member"})
    make_project(db, "OPS", {other: "member"})
    return signed_in(app, member)


def _new(api: Api, title: str, **fields: object) -> dict:
    response = api.post("/projects/MKT/issues", json={"title": title, **fields})
    assert response.status_code == 201, response.text
    return response.json()


def _titles(api: Api, q: str, **params: object) -> list[str]:
    response = api.get("/search", params={"q": q, **params})
    assert response.status_code == 200, response.text
    return [i["title"] for i in response.json()["items"]]


def test_team_sample_queries(api: Api) -> None:
    """English words and plurals, Devanagari, Nepali in Latin letters with spelling variants."""
    _new(api, "Print flyers for the launch event")
    _new(api, "कार्यक्रमको तयारी गर्नुहोस्", description_md="सबै टोलीलाई जानकारी")
    _new(api, "Karyakram ko budget", description_md="Hall booking and khana")
    _new(api, "Fix login page", description_md="The **Reset password** link is broken")
    assert _titles(api, "flyer") == ["Print flyers for the launch event"]
    assert _titles(api, "events") == ["Print flyers for the launch event"]
    assert _titles(api, "कार्यक्रम") == ["कार्यक्रमको तयारी गर्नुहोस्"]
    assert _titles(api, "टोलीलाई") == ["कार्यक्रमको तयारी गर्नुहोस्"]
    assert _titles(api, "karyakram") == ["Karyakram ko budget"]
    assert _titles(api, "karyakaram") == ["Karyakram ko budget"]  # a common spelling variant
    assert _titles(api, "khana") == ["Karyakram ko budget"]
    assert _titles(api, "reset password") == ["Fix login page"]
    assert _titles(api, "nothing like this") == []


def test_zero_width_joiners_do_not_matter(api: Api) -> None:
    _new(api, "रक्‍षा बजेट")  # with ZWJ
    assert _titles(api, "रक्षा") == ["रक्‍षा बजेट"]


def test_unchanged_template_prompts_are_not_searchable(api: Api) -> None:
    body = "**What happened?**\n_Describe what went wrong._\n\nPrinter jams on page two"
    _new(api, "Printer problem", template_key="bug", description_md=body)
    assert _titles(api, "Describe what went wrong") == []
    assert _titles(api, "jams") == ["Printer problem"]


def test_typing_a_key_jumps_to_the_issue(api: Api) -> None:
    issue = _new(api, "Anything")
    for query in (issue["key"].lower(), "MKT-१", " mkt-1 "):
        assert api.get("/search", params={"q": query}).json()["jump"] == "MKT-1"
    assert api.get("/search", params={"q": "OPS-1"}).json()["jump"] is None


def test_search_only_covers_visible_projects(api: Api, app: FastAPI, db: Session) -> None:
    other = signed_in(app, make_user(db, "x@example.com"))
    _new(api, "Secret plan")
    assert [i["title"] for i in other.get("/search", params={"q": "secret"}).json()["items"]] == []
    assert api.get("/search", params={"q": "x", "project": "OPS"}).status_code == 404


def test_search_answers_the_same_for_few_and_for_many_matches(
    api: Api, app: FastAPI, db: Session, monkeypatch: pytest.MonkeyPatch
) -> None:
    """Few text matches are looked up by id, many by one statement over what the person may
    see. Both give the same items in the same order, and neither shows a hidden project."""
    from app.services import search

    other = signed_in(app, db.scalars(select(User).where(User.email == "other@example.com")).one())
    hidden = other.post("/projects/OPS/issues", json={"title": "Budget for the server room"})
    assert hidden.status_code == 201, hidden.text
    _new(api, "Budget review", priority=1)
    _new(api, "Plan the budget", description_md="Budget, budget and more budget")
    _new(api, "Team lunch", description_md="Nothing about money")
    _new(api, "Yearly budgets")
    _new(api, "Old budget")  # deleted: in neither answer
    db.execute(
        update(Issue).where(Issue.title == "Old budget").values(deleted_at=datetime.now(UTC))
    )
    db.commit()

    def answers() -> list[tuple[list[str], list[str]]]:
        return [
            (_titles(api, q, **params), _titles(other, q))
            for q, params in (
                ("budget", {}),
                ("budget", {"priority": 1}),
                ("bud", {}),
                ("lunch", {}),
                ("no such thing", {}),
            )
        ]

    by_id = answers()
    assert sorted(by_id[0][0]) == ["Budget review", "Plan the budget", "Yearly budgets"]
    assert by_id[0][1] == ["Budget for the server room"]
    assert by_id[1][0] == ["Budget review"]
    assert by_id[4] == ([], [])
    monkeypatch.setattr(search, "FEW_MATCHES", 1)  # four items match "budget": the other way
    assert answers() == by_id


def test_filters_without_text_page_with_a_cursor(api: Api) -> None:
    for number in range(5):
        _new(api, f"Item {number}", priority=1 if number % 2 else 4)
    first = api.get("/search", params={"priority": 1, "limit": 1, "project": "MKT"}).json()
    assert len(first["items"]) == 1 and first["next_cursor"]
    second = api.get(
        "/search",
        params={"priority": 1, "limit": 1, "project": "MKT", "cursor": first["next_cursor"]},
    ).json()
    assert second["items"][0]["key"] != first["items"][0]["key"]


def test_a_made_up_cursor_is_refused_not_an_error(api: Api) -> None:
    import base64
    import json

    def cursor(*parts: object) -> str:
        return base64.urlsafe_b64encode(json.dumps(parts).encode()).decode().rstrip("=")

    some_id = "00000000-0000-0000-0000-000000000001"
    made_up = {
        "updated": [
            cursor("updated", "2026-12-01T00:00:00+00:00", 5),
            cursor("updated", 5, some_id),
        ],
        "priority": [cursor("priority", {"a": 1}, some_id), cursor("priority", 2**40, some_id)],
        "key": [cursor("key", "1; --", some_id), cursor("key", True, some_id)],
        "title": [cursor("title", ["x"], some_id), cursor("title", "a\u0000b", some_id)],
        "rank": [cursor("rank", 7, some_id), "!!!", cursor("rank")],
    }
    for sort, cursors in made_up.items():
        for value in cursors:
            response = api.get("/search", params={"sort": sort, "cursor": value})
            assert response.status_code == 422, (sort, value, response.text)
    # A real one still works for every order.
    _new(api, "First")
    _new(api, "Second")
    for sort in ("updated", "created", "key", "priority", "due", "title", "status", "rank"):
        first = api.get("/search", params={"sort": sort, "limit": 1}).json()
        again = api.get(
            "/search", params={"sort": sort, "limit": 1, "cursor": first["next_cursor"]}
        )
        assert again.status_code == 200, (sort, again.text)
        assert again.json()["items"][0]["key"] != first["items"][0]["key"]


def test_my_work_sections(api: Api, db: Session) -> None:
    me = api.user["id"]  # type: ignore[index]
    today = date.today()
    _new(api, "Late", assignee_id=me, due_date=str(today - timedelta(days=2)))
    _new(api, "Soon", assignee_id=me, due_date=str(today + timedelta(days=3)))
    _new(api, "Someday", assignee_id=me)
    _new(api, "Reported only")
    work = api.get("/my-work").json()
    assert [i["title"] for i in work["overdue"]] == ["Late"]
    assert [i["title"] for i in work["due_soon"]] == ["Soon"]
    assert [i["title"] for i in work["assigned"]] == ["Someday"]
    assert [i["title"] for i in work["reported"]] == ["Reported only"]


def test_my_work_uses_the_local_day(api: Api, monkeypatch: pytest.MonkeyPatch) -> None:
    """At 01:45 in Kathmandu the date in UTC is still yesterday; work due yesterday is late."""
    from app.services import common

    monkeypatch.setattr(common, "utcnow", lambda: datetime(2026, 12, 11, 20, 0, tzinfo=UTC))
    me = api.user["id"]  # type: ignore[index]
    _new(api, "Due on the 11th", assignee_id=me, due_date="2026-12-11")
    _new(api, "Due on the 12th", assignee_id=me, due_date="2026-12-12")
    _new(api, "Due on the 19th", assignee_id=me, due_date="2026-12-19")
    _new(api, "Due on the 20th", assignee_id=me, due_date="2026-12-20")
    work = api.get("/my-work").json()
    assert [i["title"] for i in work["overdue"]] == ["Due on the 11th"]
    assert [i["title"] for i in work["due_soon"]] == ["Due on the 12th", "Due on the 19th"]
    assert [i["title"] for i in work["assigned"]] == ["Due on the 20th"]


def test_calendar_range(api: Api) -> None:
    _new(api, "In range", due_date="2026-12-10")
    _new(api, "Out of range", due_date="2027-03-10")
    items = api.get("/calendar", params={"from": "2026-12-01", "to": "2026-12-31"}).json()
    assert [i["title"] for i in items] == ["In range"]
    assert (
        api.get("/calendar", params={"from": "2026-01-01", "to": "2026-12-31"}).status_code == 422
    )


def test_saved_filters_are_private_and_checked(api: Api, app: FastAPI, db: Session) -> None:
    created = api.post(
        "/saved-filters", json={"name": "My urgent", "query": {"priority": [1], "project": "mkt"}}
    )
    assert created.status_code == 201, created.text
    assert created.json()["project"]["key"] == "MKT"
    assert api.post("/saved-filters", json={"name": "my URGENT", "query": {}}).status_code == 409
    # A project the person can't see is refused (architecture.md 4.1).
    assert (
        api.post("/saved-filters", json={"name": "Spy", "query": {"project": "OPS"}}).status_code
        == 404
    )
    assert (
        api.post("/saved-filters", json={"name": "Bad", "query": {"priority": "high"}}).status_code
        == 422
    )
    other = signed_in(app, make_user(db, "x@example.com"))
    assert other.get("/saved-filters").json() == []
    filter_id = created.json()["id"]
    assert other.patch(f"/saved-filters/{filter_id}", json={"name": "mine now"}).status_code == 404
    renamed = api.patch(f"/saved-filters/{filter_id}", json={"name": "Urgent"})
    assert renamed.json()["name"] == "Urgent"
    assert api.delete(f"/saved-filters/{filter_id}").status_code == 204
    assert api.get("/saved-filters").json() == []
