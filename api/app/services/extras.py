"""Project pages, teams, custom fields, workflow rules and task followers."""

from __future__ import annotations

import uuid
from typing import Any

from sqlalchemy import delete, func, select, update
from sqlalchemy.orm import Session

from app.authz import Ctx
from app.core.errors import AppError
from app.core.markdown import mentioned_user_ids, render
from app.core.text import clean, clean_line
from app.models import (
    CustomField,
    Issue,
    IssueFollower,
    Page,
    Status,
    Team,
    TeamMember,
    User,
    WorkflowRule,
)
from app.models.extras import FIELD_KINDS, RULE_ACTIONS, RULE_TRIGGERS
from app.services.common import audit, field_error, user_brief, users_by_id, utcnow
from app.services.issues import require_live
from app.services.projects import add_members, is_member

MAX_PAGE = 200_000


def _name(value: str | None, what: str, field: str = "name", limit: int = 120) -> str:
    name = clean_line(value or "")
    if not name:
        raise field_error(field, f"Give the {what} a name.")
    return name[:limit]


# --- pages ------------------------------------------------------------------------------
def page_out(
    db: Session, page: Page, users: dict[uuid.UUID, User], *, body: bool = False
) -> dict[str, Any]:
    out: dict[str, Any] = {
        "id": page.id,
        "title": page.title,
        "created_by": user_brief(users.get(page.created_by)) if page.created_by else None,
        "updated_by": user_brief(users.get(page.updated_by)) if page.updated_by else None,
        "created_at": page.created_at,
        "updated_at": page.updated_at,
    }
    if body:
        names = users_by_id(db, set(mentioned_user_ids(page.body_md)))
        out["body_md"] = page.body_md
        out["body_html"] = render(page.body_md, {u.id: u.display_name for u in names.values()})
    return out


def list_pages(db: Session, project_id: uuid.UUID) -> list[dict[str, Any]]:
    pages = db.scalars(
        select(Page).where(Page.project_id == project_id).order_by(func.lower(Page.title))
    ).all()
    users = users_by_id(db, {p.created_by for p in pages} | {p.updated_by for p in pages})
    return [page_out(db, page, users) for page in pages]


def _page_detail(db: Session, page: Page) -> dict[str, Any]:
    return page_out(db, page, users_by_id(db, {page.created_by, page.updated_by}), body=True)


def insert_page(
    db: Session, project_id: uuid.UUID, actor_id: uuid.UUID | None, title: str, body_md: str
) -> Page:
    page = Page(
        project_id=project_id,
        title=_name(title, "page", "title", 200),
        body_md=clean(body_md or "")[:MAX_PAGE],
        created_by=actor_id,
        updated_by=actor_id,
    )
    db.add(page)
    db.flush()
    return page


def create_page(ctx: Ctx, title: str, body_md: str) -> dict[str, Any]:
    assert ctx.project is not None
    return _page_detail(
        ctx.db, insert_page(ctx.db, ctx.project.id, ctx.actor.user_id, title, body_md)
    )


def get_page(ctx: Ctx) -> dict[str, Any]:
    return _page_detail(ctx.db, ctx.resource)


def update_page(ctx: Ctx, data: dict[str, Any]) -> dict[str, Any]:
    page: Page = ctx.resource
    if data.get("title") is not None:
        page.title = _name(data["title"], "page", "title", 200)
    if data.get("body_md") is not None:
        page.body_md = clean(data["body_md"])[:MAX_PAGE]
    page.updated_by = ctx.actor.user_id
    page.updated_at = utcnow()
    ctx.db.flush()
    return _page_detail(ctx.db, page)


def delete_page(ctx: Ctx) -> None:
    ctx.db.delete(ctx.resource)
    ctx.db.flush()


# --- teams ------------------------------------------------------------------------------
def _team_members(db: Session, team_ids: list[uuid.UUID]) -> dict[uuid.UUID, list[User]]:
    result: dict[uuid.UUID, list[User]] = {team_id: [] for team_id in team_ids}
    if not team_ids:
        return result
    for team_id, user in db.execute(
        select(TeamMember.team_id, User)
        .join(User, User.id == TeamMember.user_id)
        .where(TeamMember.team_id.in_(team_ids))
        .order_by(func.lower(User.display_name))
    ):
        result[team_id].append(user)
    return result


def team_out(team: Team, members: list[User]) -> dict[str, Any]:
    return {
        "id": team.id,
        "name": team.name,
        "description": team.description,
        "members": [user_brief(user) for user in members],
    }


def list_teams(db: Session) -> list[dict[str, Any]]:
    teams = db.scalars(select(Team).order_by(func.lower(Team.name))).all()
    members = _team_members(db, [t.id for t in teams])
    return [team_out(team, members[team.id]) for team in teams]


def _team(db: Session, team_id: uuid.UUID) -> Team:
    team = db.get(Team, team_id)
    if team is None:
        raise AppError("not_found")
    return team


def _check_team_name(db: Session, name: str, own: uuid.UUID | None) -> None:
    clash = db.scalar(select(Team.id).where(func.lower(Team.name) == name.lower()))
    if clash is not None and clash != own:
        raise field_error("name", "There is already a team with that name.")


def _set_team_members(db: Session, team: Team, user_ids: list[uuid.UUID]) -> None:
    wanted = set(user_ids)
    found = set(db.scalars(select(User.id).where(User.id.in_(wanted)))) if wanted else set()
    if found != wanted:
        raise field_error("user_ids", "Choose people who have a Planwise account.")
    db.execute(delete(TeamMember).where(TeamMember.team_id == team.id))
    for user_id in wanted:
        db.add(TeamMember(team_id=team.id, user_id=user_id))
    db.flush()


def _team_detail(db: Session, team: Team) -> dict[str, Any]:
    return team_out(team, _team_members(db, [team.id])[team.id])


def insert_team(db: Session, name: str, description: str, user_ids: list[uuid.UUID]) -> Team:
    value = _name(name, "team")
    _check_team_name(db, value, None)
    team = Team(name=value, description=clean_line(description or "")[:500])
    db.add(team)
    db.flush()
    _set_team_members(db, team, user_ids)
    return team


def create_team(ctx: Ctx, data: dict[str, Any]) -> dict[str, Any]:
    team = insert_team(
        ctx.db, data.get("name") or "", data.get("description") or "", data.get("user_ids") or []
    )
    audit(
        ctx.db, ctx.actor.user_id, "team.create", target_type="team", target_id=team.id, ip=ctx.ip
    )
    return _team_detail(ctx.db, team)


def update_team(ctx: Ctx, team_id: uuid.UUID, data: dict[str, Any]) -> dict[str, Any]:
    team = _team(ctx.db, team_id)
    if data.get("name") is not None:
        value = _name(data["name"], "team")
        _check_team_name(ctx.db, value, team.id)
        team.name = value
    if data.get("description") is not None:
        team.description = clean_line(data["description"])[:500]
    if data.get("user_ids") is not None:
        _set_team_members(ctx.db, team, data["user_ids"])
    ctx.db.flush()
    return _team_detail(ctx.db, team)


def delete_team(ctx: Ctx, team_id: uuid.UUID) -> None:
    team = _team(ctx.db, team_id)
    audit(
        ctx.db, ctx.actor.user_id, "team.delete", target_type="team", target_id=team.id, ip=ctx.ip
    )
    ctx.db.delete(team)
    ctx.db.flush()


def add_team_to_project(ctx: Ctx, team_id: uuid.UUID, role: str) -> dict[str, Any]:
    """Copy the team's active people into the project. Existing members keep their role."""
    assert ctx.project is not None
    team = _team(ctx.db, team_id)
    # Portal-only accounts never join projects.
    user_ids = list(
        ctx.db.scalars(
            select(TeamMember.user_id)
            .join(User, User.id == TeamMember.user_id)
            .where(
                TeamMember.team_id == team.id,
                User.is_active.is_(True),
                User.account_type != "requester",
            )
        )
    )
    added = add_members(ctx.db, ctx.project.id, user_ids, role)
    audit(
        ctx.db,
        ctx.actor.user_id,
        "member.add_team",
        target_type="project",
        target_id=ctx.project.id,
        ip=ctx.ip,
        details={"team": team.name, "added": added, "role": role},
    )
    return {"team": team.name, "added": added, "already_members": len(user_ids) - added}


# --- custom fields ------------------------------------------------------------------------
def field_out(field: CustomField) -> dict[str, Any]:
    return {
        "id": field.id,
        "name": field.name,
        "kind": field.kind,
        "options": field.options or [],
        "position": field.position,
    }


def list_fields(db: Session, project_id: uuid.UUID) -> list[dict[str, Any]]:
    fields = db.scalars(
        select(CustomField)
        .where(CustomField.project_id == project_id)
        .order_by(CustomField.position, CustomField.created_at)
    )
    return [field_out(field) for field in fields]


def _options(kind: str, raw: Any) -> list[str]:
    if kind != "select":
        return []
    options: list[str] = []
    for item in raw or []:
        value = clean_line(str(item))[:80]
        if value and value not in options:
            options.append(value)
    if not options:
        raise field_error("options", "Add at least one option for a choice field.")
    return options[:30]


def _check_field_name(db: Session, project_id: uuid.UUID, name: str, own: uuid.UUID | None) -> None:
    clash = db.scalar(
        select(CustomField.id).where(
            CustomField.project_id == project_id, func.lower(CustomField.name) == name.lower()
        )
    )
    if clash is not None and clash != own:
        raise field_error("name", "This project already has a field with that name.")


def insert_field(
    db: Session, project_id: uuid.UUID, name: str, kind: str, options: Any = None
) -> CustomField:
    value = _name(name, "field", limit=60)
    if kind not in FIELD_KINDS:
        raise field_error("kind", "Choose text, number, date or choice.")
    _check_field_name(db, project_id, value, None)
    count = db.scalar(
        select(func.count()).select_from(CustomField).where(CustomField.project_id == project_id)
    )
    if (count or 0) >= 20:
        raise field_error("name", "A project can have up to 20 custom fields.")
    field = CustomField(
        project_id=project_id,
        name=value,
        kind=kind,
        options=_options(kind, options),
        position=count or 0,
    )
    db.add(field)
    db.flush()
    return field


def create_field(ctx: Ctx, data: dict[str, Any]) -> dict[str, Any]:
    assert ctx.project is not None
    return field_out(
        insert_field(
            ctx.db,
            ctx.project.id,
            data.get("name") or "",
            data.get("kind") or "text",
            data.get("options"),
        )
    )


def update_field(ctx: Ctx, data: dict[str, Any]) -> dict[str, Any]:
    assert ctx.project is not None
    field: CustomField = ctx.resource
    if data.get("name") is not None:
        value = _name(data["name"], "field", limit=60)
        _check_field_name(ctx.db, ctx.project.id, value, field.id)
        field.name = value
    if data.get("options") is not None:
        field.options = _options(field.kind, data["options"])
    ctx.db.flush()
    return field_out(field)


def delete_field(ctx: Ctx) -> None:
    """Removes the field and the values tasks hold for it."""
    assert ctx.project is not None
    field: CustomField = ctx.resource
    ctx.db.execute(
        update(Issue)
        .where(Issue.project_id == ctx.project.id, Issue.custom_fields.has_key(str(field.id)))
        .values(custom_fields=Issue.custom_fields.op("-")(str(field.id)))
    )
    ctx.db.delete(field)
    ctx.db.flush()


# --- workflow rules -----------------------------------------------------------------------
def rule_out(
    rule: WorkflowRule, statuses: dict[uuid.UUID, Status], users: dict[uuid.UUID, User]
) -> dict[str, Any]:
    status = statuses.get(rule.to_status_id) if rule.to_status_id else None
    return {
        "id": rule.id,
        "name": rule.name,
        "trigger": rule.trigger,
        "to_status": {"id": status.id, "name": status.name} if status else None,
        "action": rule.action,
        "action_user": user_brief(users.get(rule.action_user_id)) if rule.action_user_id else None,
        "action_priority": rule.action_priority,
        "is_active": rule.is_active,
    }


def _rules_out(db: Session, project_id: uuid.UUID, rules: list[WorkflowRule]) -> list[Any]:
    statuses = {s.id: s for s in db.scalars(select(Status).where(Status.project_id == project_id))}
    users = users_by_id(db, {r.action_user_id for r in rules})
    return [rule_out(rule, statuses, users) for rule in rules]


def list_rules(db: Session, project_id: uuid.UUID) -> list[dict[str, Any]]:
    rules = db.scalars(
        select(WorkflowRule)
        .where(WorkflowRule.project_id == project_id)
        .order_by(WorkflowRule.created_at)
    ).all()
    return _rules_out(db, project_id, list(rules))


def _check_rule(db: Session, project_id: uuid.UUID, rule: WorkflowRule) -> None:
    if rule.trigger not in RULE_TRIGGERS:
        raise field_error("trigger", "Choose when the rule runs.")
    if rule.action not in RULE_ACTIONS:
        raise field_error("action", "Choose what the rule does.")
    if rule.trigger != "status_changed":
        rule.to_status_id = None
    if rule.to_status_id is not None:
        status = db.get(Status, rule.to_status_id)
        if status is None or status.project_id != project_id:
            raise field_error("to_status_id", "Choose a status from this project.")
    if rule.action in ("notify_user", "assign_user"):
        if rule.action_user_id is None or not is_member(db, project_id, rule.action_user_id):
            raise field_error("action_user_id", "Choose a member of this project.")
        rule.action_priority = None
    else:
        if rule.action_priority is None or not 1 <= rule.action_priority <= 5:
            raise field_error("action_priority", "Choose a priority.")
        rule.action_user_id = None


def insert_rule(
    db: Session, project_id: uuid.UUID, actor_id: uuid.UUID | None, data: dict[str, Any]
) -> WorkflowRule:
    rule = WorkflowRule(
        project_id=project_id,
        name=_name(data.get("name"), "rule"),
        trigger=data.get("trigger") or "",
        to_status_id=data.get("to_status_id"),
        action=data.get("action") or "",
        action_user_id=data.get("action_user_id"),
        action_priority=data.get("action_priority"),
        is_active=data.get("is_active", True) is not False,
        created_by=actor_id,
    )
    _check_rule(db, project_id, rule)
    count = db.scalar(
        select(func.count()).select_from(WorkflowRule).where(WorkflowRule.project_id == project_id)
    )
    if (count or 0) >= 20:
        raise field_error("name", "A project can have up to 20 rules.")
    db.add(rule)
    db.flush()
    return rule


def create_rule(ctx: Ctx, data: dict[str, Any]) -> dict[str, Any]:
    assert ctx.project is not None
    rule = insert_rule(ctx.db, ctx.project.id, ctx.actor.user_id, data)
    return _rules_out(ctx.db, ctx.project.id, [rule])[0]


def update_rule(ctx: Ctx, data: dict[str, Any]) -> dict[str, Any]:
    assert ctx.project is not None
    rule: WorkflowRule = ctx.resource
    if data.get("name") is not None:
        rule.name = _name(data["name"], "rule")
    for key in ("trigger", "action", "to_status_id", "action_user_id", "action_priority"):
        if key in data:
            setattr(rule, key, data[key])
    if data.get("is_active") is not None:
        rule.is_active = bool(data["is_active"])
    # The check reads the database; the new values must not be written before it has passed
    # (a person or status that does not exist broke the foreign key: an internal error).
    with ctx.db.no_autoflush:
        _check_rule(ctx.db, ctx.project.id, rule)
    rule.updated_at = utcnow()
    ctx.db.flush()
    return _rules_out(ctx.db, ctx.project.id, [rule])[0]


def delete_rule(ctx: Ctx) -> None:
    ctx.db.delete(ctx.resource)
    ctx.db.flush()


# --- followers --------------------------------------------------------------------------
def set_following(ctx: Ctx, following: bool) -> None:
    assert ctx.project is not None
    issue: Issue = ctx.resource
    require_live(issue)
    existing = ctx.db.get(IssueFollower, (issue.id, ctx.actor.user_id))
    if following and existing is None:
        ctx.db.add(
            IssueFollower(project_id=ctx.project.id, issue_id=issue.id, user_id=ctx.actor.user_id)
        )
    elif not following and existing is not None:
        ctx.db.delete(existing)
    ctx.db.flush()
