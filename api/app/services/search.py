"""Search, My Work, calendar and saved filters (architecture.md 7, M14, D11).

Free-text search is one SQL statement over the issues a person can see:
    full-text (simple and english configs) OR ILIKE on the title and the indexed
    description (unchanged template lines removed) OR trigram
    word-similarity on the title, ranked by the best of ts_rank and word_similarity,
    top 50, no cursor.
Typing an issue key jumps to it (any case, Devanagari digits allowed).
"""

from __future__ import annotations

import uuid
from datetime import date, timedelta
from typing import Any, Literal

from pydantic import BaseModel, Field, ValidationError
from sqlalchemy import func, literal, literal_column, or_, select
from sqlalchemy.orm import Session

from app.authz import visible_project_ids
from app.core.errors import AppError
from app.core.session import Actor
from app.core.text import escape_like, for_search, parse_issue_key
from app.models import Issue, Project, SavedFilter, Status
from app.services.common import field_error, utcnow
from app.services.issues import IssueFilters, filtered, issue_key, issues_out, list_issues

SEARCH_LIMIT = 50
FEW_MATCHES = 300  # up to this many text matches are looked up by id (see search)
MAX_QUERY = 200


def project_by_key(db: Session, actor: Actor, key: str) -> Project:
    project = db.scalar(
        select(Project).where(
            Project.key == key.strip().upper(), Project.id.in_(visible_project_ids(actor))
        )
    )
    if project is None:
        raise AppError("not_found")
    return project


def jump_target(db: Session, actor: Actor, query: str) -> str | None:
    parsed = parse_issue_key(query)
    if parsed is None:
        return None
    found = db.execute(
        select(Project, Issue)
        .join(Issue, Issue.project_id == Project.id)
        .where(
            Project.key == parsed[0],
            Issue.number == parsed[1],
            Project.id.in_(visible_project_ids(actor)),
        )
    ).first()
    return issue_key(found[0], found[1]) if found else None


def search(
    db: Session,
    actor: Actor,
    text: str,
    filters: IssueFilters,
    *,
    sort: str = "updated",
    cursor: str | None = None,
    limit: int = 50,
) -> dict[str, Any]:
    query_text = for_search(text or "").strip()[:MAX_QUERY]
    if not query_text:
        return {
            **list_issues(db, actor, filters, sort=sort, cursor=cursor, limit=limit),
            "jump": None,
        }
    jump = jump_target(db, actor, query_text)
    simple = func.websearch_to_tsquery(literal_column("'simple'::regconfig"), query_text)
    english = func.websearch_to_tsquery(literal_column("'english'::regconfig"), query_text)
    like = f"%{escape_like(query_text)}%"
    similarity = func.word_similarity(query_text, Issue.title)
    score = func.greatest(
        func.ts_rank(Issue.search_vector, simple),
        func.ts_rank(Issue.search_vector, english),
        similarity,
    )
    matches = or_(
        Issue.search_vector.op("@@")(simple),
        Issue.search_vector.op("@@")(english),
        Issue.title.ilike(like, escape="\\"),
        Issue.search_body.ilike(like, escape="\\"),
        literal(query_text).op("<%")(Issue.title),
    )
    # Most searches match few items. Finding those by their text first (the text indexes
    # answer that in a few milliseconds) and then checking which of them the person may see
    # is far cheaper than what the planner picks for one statement: for a project member it
    # walks every item of their projects and tests the text of each, about 350 ms at 50,000
    # items even when nothing matches. A text that many items contain keeps the one statement.
    found = db.scalars(
        select(Issue.id).where(Issue.deleted_at.is_(None), matches).limit(FEW_MATCHES + 1)
    ).all()
    if not found:
        return {"items": [], "next_cursor": None, "jump": jump}
    statement = (
        filtered(actor, filters)
        .where(Issue.id.in_(found) if len(found) <= FEW_MATCHES else matches)
        .order_by(score.desc(), Issue.updated_at.desc())
        .limit(SEARCH_LIMIT)
    )
    issues = db.scalars(statement).all()
    return {"items": issues_out(db, issues), "next_cursor": None, "jump": jump}


def my_work(db: Session, actor: Actor, today: date) -> dict[str, Any]:
    """`today` is the date in the Planwise time zone: a day that has begun here is overdue
    here, whatever the date still is in UTC."""
    base = filtered(actor, IssueFilters(assignee="me", not_done=True))
    overdue = db.scalars(
        base.where(Issue.due_date < today).order_by(Issue.due_date, Issue.priority).limit(100)
    ).all()
    soon = db.scalars(
        base.where(Issue.due_date >= today, Issue.due_date <= today + timedelta(days=7))
        .order_by(Issue.due_date, Issue.priority)
        .limit(100)
    ).all()
    later = db.scalars(
        base.where(or_(Issue.due_date.is_(None), Issue.due_date > today + timedelta(days=7)))
        .order_by(Issue.priority, Issue.due_date.nulls_last(), Issue.updated_at.desc())
        .limit(100)
    ).all()
    reported = db.scalars(
        filtered(actor, IssueFilters(reporter_me=True, not_done=True))
        .where(or_(Issue.assignee_id.is_(None), Issue.assignee_id != actor.user_id))
        .order_by(Issue.updated_at.desc())
        .limit(50)
    ).all()
    everything = [*overdue, *soon, *later, *reported]
    rendered = {item["id"]: item for item in issues_out(db, everything)}
    return {
        "overdue": [rendered[i.id] for i in overdue],
        "due_soon": [rendered[i.id] for i in soon],
        "assigned": [rendered[i.id] for i in later],
        "reported": [rendered[i.id] for i in reported],
    }


def calendar(
    db: Session, actor: Actor, start: date, end: date, filters: IssueFilters
) -> list[dict[str, Any]]:
    if end < start or (end - start).days > 62:
        raise field_error("to", "Show at most two months at a time.")
    filters.due_from, filters.due_to = start, end
    issues = db.scalars(
        filtered(actor, filters).order_by(Issue.due_date, Status.position, Issue.rank).limit(500)
    ).all()
    return issues_out(db, issues)


# --- saved filters --------------------------------------------------------------------
class FilterQueryV1(BaseModel):
    """The stored shape of a saved filter (schema_version 1, architecture.md M20)."""

    q: str | None = Field(default=None, max_length=MAX_QUERY)
    project: str | None = Field(default=None, max_length=10)
    status: list[uuid.UUID] = Field(default_factory=list, max_length=20)
    category: list[Literal["todo", "in_progress", "done"]] = Field(default_factory=list)
    assignee: str | None = Field(default=None, max_length=40)
    label: list[uuid.UUID] = Field(default_factory=list, max_length=20)
    type: list[Literal["task", "bug", "story", "epic"]] = Field(default_factory=list)
    priority: list[int] = Field(default_factory=list, max_length=5)
    due_from: date | None = None
    due_to: date | None = None
    open_only: bool = False
    sort: str | None = Field(default=None, max_length=20)


def saved_out(item: SavedFilter, project: Project | None) -> dict[str, Any]:
    return {
        "id": item.id,
        "name": item.name,
        "project": {"key": project.key, "name": project.name} if project else None,
        "query": item.query,
        "schema_version": item.schema_version,
        "updated_at": item.updated_at,
    }


def list_saved(db: Session, actor: Actor) -> list[dict[str, Any]]:
    rows = db.execute(
        select(SavedFilter, Project)
        .outerjoin(Project, Project.id == SavedFilter.project_id)
        .where(SavedFilter.owner_id == actor.user_id)
        .order_by(func.lower(SavedFilter.name))
    ).all()
    # A filter for a project the person can no longer see keeps its name but shows no project.
    visible = set(db.scalars(visible_project_ids(actor)))
    return [
        saved_out(item, project if project and project.id in visible else None)
        for item, project in rows
    ]


def _own(db: Session, actor: Actor, filter_id: uuid.UUID) -> SavedFilter:
    item = db.get(SavedFilter, filter_id)
    if item is None or item.owner_id != actor.user_id:
        raise AppError("not_found", message="We can't find that saved filter.")
    return item


def _validated(
    db: Session, actor: Actor, query: dict[str, Any]
) -> tuple[dict[str, Any], Project | None]:
    try:
        parsed = FilterQueryV1.model_validate(query)
    except ValidationError as exc:
        raise field_error("query", "This filter isn't valid.") from exc
    project = project_by_key(db, actor, parsed.project) if parsed.project else None
    return parsed.model_dump(mode="json", exclude_defaults=True), project


def _name(value: str) -> str:
    name = " ".join(value.split())
    if not name:
        raise field_error("name", "Give the filter a name.")
    return name[:80]


def create_saved(db: Session, actor: Actor, name: str, query: dict[str, Any]) -> dict[str, Any]:
    clean_query, project = _validated(db, actor, query)
    name = _name(name)
    exists = db.scalar(
        select(SavedFilter.id).where(
            SavedFilter.owner_id == actor.user_id, func.lower(SavedFilter.name) == name.lower()
        )
    )
    if exists:
        raise AppError("conflict", message=f"You already have a filter called “{name}”.")
    item = SavedFilter(
        owner_id=actor.user_id,
        project_id=project.id if project else None,
        name=name,
        query=clean_query,
    )
    db.add(item)
    db.flush()
    return saved_out(item, project)


def update_saved(
    db: Session, actor: Actor, filter_id: uuid.UUID, name: str | None, query: dict[str, Any] | None
) -> dict[str, Any]:
    item = _own(db, actor, filter_id)
    project = db.get(Project, item.project_id) if item.project_id else None
    if name is not None:
        new_name = _name(name)
        clash = db.scalar(
            select(SavedFilter.id).where(
                SavedFilter.owner_id == actor.user_id,
                func.lower(SavedFilter.name) == new_name.lower(),
                SavedFilter.id != item.id,
            )
        )
        if clash:
            raise AppError("conflict", message=f"You already have a filter called “{new_name}”.")
        item.name = new_name
    if query is not None:
        item.query, project = _validated(db, actor, query)
        item.project_id = project.id if project else None
    item.updated_at = utcnow()
    db.flush()
    return saved_out(item, project)


def delete_saved(db: Session, actor: Actor, filter_id: uuid.UUID) -> None:
    db.delete(_own(db, actor, filter_id))
