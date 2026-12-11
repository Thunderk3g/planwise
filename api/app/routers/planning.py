"""/api/v1: phases, task lists, the project outline, dependencies, time logs, the weekly
timesheet, approvals, the home dashboard, documents, pages, teams, custom fields, workflow
rules and following a task."""

from __future__ import annotations

import uuid
from datetime import date
from typing import Any, Literal

from fastapi import APIRouter, Response
from pydantic import BaseModel, Field

from app.authz import Ctx, require
from app.services import extras, home, planning, timelogs
from app.services import issues as issue_service
from app.services.common import TimeOfDay, utcnow

router = APIRouter(tags=["planning"])

Role = Literal["viewer", "member", "admin"]


class PhaseIn(BaseModel):
    name: str = Field(max_length=120)
    owner_id: uuid.UUID | None = None
    start_date: date | None = None
    end_date: date | None = None


class PhasePatch(BaseModel):
    name: str | None = Field(default=None, max_length=120)
    owner_id: uuid.UUID | None = None
    start_date: date | None = None
    end_date: date | None = None


class TaskListIn(BaseModel):
    name: str = Field(max_length=120)
    phase_id: uuid.UUID | None = None


class TaskListPatch(BaseModel):
    name: str | None = Field(default=None, max_length=120)
    phase_id: uuid.UUID | None = None


class DependencyIn(BaseModel):
    predecessor_key: str = Field(max_length=40)


class TimeLogIn(BaseModel):
    hours: float | None = Field(default=None, gt=0, le=24)  # or worked out from the times
    log_date: date | None = None
    start_time: TimeOfDay | None = None
    end_time: TimeOfDay | None = None
    is_billable: bool = True
    note: str = Field(default="", max_length=500)


class TimeLogPatch(BaseModel):
    hours: float | None = Field(default=None, gt=0, le=24)
    log_date: date | None = None
    start_time: TimeOfDay | None = None
    end_time: TimeOfDay | None = None
    is_billable: bool | None = None
    note: str | None = Field(default=None, max_length=500)


class DayIn(BaseModel):
    log_date: date
    hours: float = Field(ge=0, le=24)


class PageIn(BaseModel):
    title: str = Field(max_length=200)
    body_md: str = Field(default="", max_length=200_000)


class PagePatch(BaseModel):
    title: str | None = Field(default=None, max_length=200)
    body_md: str | None = Field(default=None, max_length=200_000)


class TeamIn(BaseModel):
    name: str = Field(max_length=120)
    description: str = Field(default="", max_length=500)
    user_ids: list[uuid.UUID] = Field(default_factory=list, max_length=200)


class TeamPatch(BaseModel):
    name: str | None = Field(default=None, max_length=120)
    description: str | None = Field(default=None, max_length=500)
    user_ids: list[uuid.UUID] | None = Field(default=None, max_length=200)


class AddTeamIn(BaseModel):
    role: Role = "member"


class FieldIn(BaseModel):
    name: str = Field(max_length=60)
    kind: Literal["text", "number", "date", "select"] = "text"
    options: list[str] = Field(default_factory=list, max_length=30)


class FieldPatch(BaseModel):
    name: str | None = Field(default=None, max_length=60)
    options: list[str] | None = Field(default=None, max_length=30)


class RuleIn(BaseModel):
    name: str = Field(max_length=120)
    trigger: Literal["created", "status_changed"]
    to_status_id: uuid.UUID | None = None
    action: Literal["notify_user", "assign_user", "set_priority"]
    action_user_id: uuid.UUID | None = None
    action_priority: int | None = Field(default=None, ge=1, le=5)
    is_active: bool = True


class RulePatch(BaseModel):
    name: str | None = Field(default=None, max_length=120)
    trigger: Literal["created", "status_changed"] | None = None
    to_status_id: uuid.UUID | None = None
    action: Literal["notify_user", "assign_user", "set_priority"] | None = None
    action_user_id: uuid.UUID | None = None
    action_priority: int | None = Field(default=None, ge=1, le=5)
    is_active: bool | None = None


# --- home, timesheet, approvals ---------------------------------------------------------
@router.get("/home")
def home_dashboard(ctx: Ctx = require("home.read")) -> dict[str, Any]:
    return home.home(ctx.db, ctx.actor, ctx.settings)


@router.get("/timesheet")
def timesheet(week: date | None = None, ctx: Ctx = require("timesheet.read")) -> dict[str, Any]:
    day = week or utcnow().astimezone(ctx.settings.tz).date()
    return timelogs.timesheet(ctx.db, ctx.actor, day)


@router.get("/approvals")
def approvals(
    state: Literal["pending", "approved", "rejected"] = "pending",
    ctx: Ctx = require("approvals.read"),
) -> dict[str, Any]:
    return timelogs.approvals(ctx.db, ctx.actor, state)


# --- outline, phases, task lists ----------------------------------------------------------
@router.get("/projects/{key}/outline")
def outline(key: str, ctx: Ctx = require("outline.read")) -> dict[str, Any]:
    assert ctx.project is not None
    return planning.outline(ctx.db, ctx.project)


@router.post("/projects/{key}/phases", status_code=201)
def create_phase(key: str, body: PhaseIn, ctx: Ctx = require("phases.create")) -> dict[str, Any]:
    return planning.create_phase(ctx, body.model_dump())


@router.patch("/projects/{key}/phases/{phase_id}")
def update_phase(
    key: str, phase_id: uuid.UUID, body: PhasePatch, ctx: Ctx = require("phases.update")
) -> dict[str, Any]:
    return planning.update_phase(ctx, body.model_dump(exclude_unset=True))


@router.delete("/projects/{key}/phases/{phase_id}", status_code=204)
def delete_phase(key: str, phase_id: uuid.UUID, ctx: Ctx = require("phases.delete")) -> Response:
    planning.delete_phase(ctx)
    return Response(status_code=204)


@router.post("/projects/{key}/task-lists", status_code=201)
def create_task_list(
    key: str, body: TaskListIn, ctx: Ctx = require("task_lists.create")
) -> dict[str, Any]:
    return planning.create_task_list(ctx, body.model_dump())


@router.patch("/projects/{key}/task-lists/{task_list_id}")
def update_task_list(
    key: str,
    task_list_id: uuid.UUID,
    body: TaskListPatch,
    ctx: Ctx = require("task_lists.update"),
) -> dict[str, Any]:
    return planning.update_task_list(ctx, body.model_dump(exclude_unset=True))


@router.delete("/projects/{key}/task-lists/{task_list_id}", status_code=204)
def delete_task_list(
    key: str, task_list_id: uuid.UUID, ctx: Ctx = require("task_lists.delete")
) -> Response:
    planning.delete_task_list(ctx)
    return Response(status_code=204)


@router.get("/projects/{key}/documents")
def documents(key: str, ctx: Ctx = require("documents.list")) -> list[Any]:
    assert ctx.project is not None
    return planning.documents(ctx.db, ctx.project)


# --- dependencies -----------------------------------------------------------------------
@router.post("/issues/{issue_key}/dependencies", status_code=201)
def add_dependency(
    issue_key: str, body: DependencyIn, ctx: Ctx = require("issue.dependencies.add")
) -> dict[str, Any]:
    issue = planning.add_dependency(ctx, body.predecessor_key)
    return issue_service.issue_detail(ctx.db, issue, ctx.actor)


@router.delete("/issues/{issue_key}/dependencies/{predecessor_id}")
def remove_dependency(
    issue_key: str, predecessor_id: uuid.UUID, ctx: Ctx = require("issue.dependencies.remove")
) -> dict[str, Any]:
    issue = planning.remove_dependency(ctx, predecessor_id)
    return issue_service.issue_detail(ctx.db, issue, ctx.actor)


# --- time logs --------------------------------------------------------------------------
@router.get("/issues/{issue_key}/time-logs")
def list_time_logs(issue_key: str, ctx: Ctx = require("issue.time_logs.list")) -> dict[str, Any]:
    return timelogs.list_for_issue(ctx.db, ctx.resource)


@router.post("/issues/{issue_key}/time-logs", status_code=201)
def add_time_log(
    issue_key: str, body: TimeLogIn, ctx: Ctx = require("issue.time_logs.add")
) -> dict[str, Any]:
    return timelogs.add_log(ctx, body.model_dump())


@router.put("/issues/{issue_key}/time-logs/day")
def set_day(
    issue_key: str, body: DayIn, ctx: Ctx = require("issue.time_logs.set_day")
) -> dict[str, Any]:
    return timelogs.set_day(ctx, body.log_date, body.hours)


@router.patch("/projects/{key}/time-logs/{time_log_id}")
def update_time_log(
    key: str, time_log_id: uuid.UUID, body: TimeLogPatch, ctx: Ctx = require("time_logs.update")
) -> dict[str, Any]:
    return timelogs.update_log(ctx, body.model_dump(exclude_unset=True))


@router.delete("/projects/{key}/time-logs/{time_log_id}", status_code=204)
def delete_time_log(
    key: str, time_log_id: uuid.UUID, ctx: Ctx = require("time_logs.delete")
) -> Response:
    timelogs.delete_log(ctx)
    return Response(status_code=204)


@router.post("/projects/{key}/time-logs/{time_log_id}/approve")
def approve_time_log(
    key: str, time_log_id: uuid.UUID, ctx: Ctx = require("time_logs.approve")
) -> dict[str, Any]:
    return timelogs.decide(ctx, True)


@router.post("/projects/{key}/time-logs/{time_log_id}/reject")
def reject_time_log(
    key: str, time_log_id: uuid.UUID, ctx: Ctx = require("time_logs.reject")
) -> dict[str, Any]:
    return timelogs.decide(ctx, False)


# --- pages ------------------------------------------------------------------------------
@router.get("/projects/{key}/pages")
def list_pages(key: str, ctx: Ctx = require("pages.list")) -> list[Any]:
    assert ctx.project is not None
    return extras.list_pages(ctx.db, ctx.project.id)


@router.post("/projects/{key}/pages", status_code=201)
def create_page(key: str, body: PageIn, ctx: Ctx = require("pages.create")) -> dict[str, Any]:
    return extras.create_page(ctx, body.title, body.body_md)


@router.get("/projects/{key}/pages/{page_id}")
def get_page(key: str, page_id: uuid.UUID, ctx: Ctx = require("pages.read")) -> dict[str, Any]:
    return extras.get_page(ctx)


@router.patch("/projects/{key}/pages/{page_id}")
def update_page(
    key: str, page_id: uuid.UUID, body: PagePatch, ctx: Ctx = require("pages.update")
) -> dict[str, Any]:
    return extras.update_page(ctx, body.model_dump(exclude_unset=True))


@router.delete("/projects/{key}/pages/{page_id}", status_code=204)
def delete_page(key: str, page_id: uuid.UUID, ctx: Ctx = require("pages.delete")) -> Response:
    extras.delete_page(ctx)
    return Response(status_code=204)


# --- teams ------------------------------------------------------------------------------
@router.get("/teams")
def list_teams(ctx: Ctx = require("teams.list")) -> list[Any]:
    return extras.list_teams(ctx.db)


@router.post("/teams", status_code=201)
def create_team(body: TeamIn, ctx: Ctx = require("teams.create")) -> dict[str, Any]:
    return extras.create_team(ctx, body.model_dump())


@router.patch("/teams/{team_id}")
def update_team(
    team_id: uuid.UUID, body: TeamPatch, ctx: Ctx = require("teams.update")
) -> dict[str, Any]:
    return extras.update_team(ctx, team_id, body.model_dump(exclude_unset=True))


@router.delete("/teams/{team_id}", status_code=204)
def delete_team(team_id: uuid.UUID, ctx: Ctx = require("teams.delete")) -> Response:
    extras.delete_team(ctx, team_id)
    return Response(status_code=204)


@router.post("/projects/{key}/teams/{team_id}/add")
def add_team(
    key: str, team_id: uuid.UUID, body: AddTeamIn, ctx: Ctx = require("members.add_team")
) -> dict[str, Any]:
    return extras.add_team_to_project(ctx, team_id, body.role)


# --- custom fields ------------------------------------------------------------------------
@router.get("/projects/{key}/fields")
def list_fields(key: str, ctx: Ctx = require("fields.list")) -> list[Any]:
    assert ctx.project is not None
    return extras.list_fields(ctx.db, ctx.project.id)


@router.post("/projects/{key}/fields", status_code=201)
def create_field(key: str, body: FieldIn, ctx: Ctx = require("fields.create")) -> dict[str, Any]:
    return extras.create_field(ctx, body.model_dump())


@router.patch("/projects/{key}/fields/{field_id}")
def update_field(
    key: str, field_id: uuid.UUID, body: FieldPatch, ctx: Ctx = require("fields.update")
) -> dict[str, Any]:
    return extras.update_field(ctx, body.model_dump(exclude_unset=True))


@router.delete("/projects/{key}/fields/{field_id}", status_code=204)
def delete_field(key: str, field_id: uuid.UUID, ctx: Ctx = require("fields.delete")) -> Response:
    extras.delete_field(ctx)
    return Response(status_code=204)


# --- workflow rules -----------------------------------------------------------------------
@router.get("/projects/{key}/rules")
def list_rules(key: str, ctx: Ctx = require("rules.list")) -> list[Any]:
    assert ctx.project is not None
    return extras.list_rules(ctx.db, ctx.project.id)


@router.post("/projects/{key}/rules", status_code=201)
def create_rule(key: str, body: RuleIn, ctx: Ctx = require("rules.create")) -> dict[str, Any]:
    return extras.create_rule(ctx, body.model_dump())


@router.patch("/projects/{key}/rules/{rule_id}")
def update_rule(
    key: str, rule_id: uuid.UUID, body: RulePatch, ctx: Ctx = require("rules.update")
) -> dict[str, Any]:
    return extras.update_rule(ctx, body.model_dump(exclude_unset=True))


@router.delete("/projects/{key}/rules/{rule_id}", status_code=204)
def delete_rule(key: str, rule_id: uuid.UUID, ctx: Ctx = require("rules.delete")) -> Response:
    extras.delete_rule(ctx)
    return Response(status_code=204)


# --- following --------------------------------------------------------------------------
@router.post("/issues/{issue_key}/follow")
def follow(issue_key: str, ctx: Ctx = require("issue.follow")) -> dict[str, Any]:
    extras.set_following(ctx, True)
    return issue_service.issue_detail(ctx.db, ctx.resource, ctx.actor)


@router.delete("/issues/{issue_key}/follow")
def unfollow(issue_key: str, ctx: Ctx = require("issue.unfollow")) -> dict[str, Any]:
    extras.set_following(ctx, False)
    return issue_service.issue_detail(ctx.db, ctx.resource, ctx.actor)
