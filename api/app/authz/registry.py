"""The action registry: one entry per thing a person can do (architecture.md 4.1, D4).

Every /api/v1 route declares exactly one action with `Depends(require("..."))`, except the
public routes listed in app.core.session.PUBLIC_PATHS. A route-walk test enforces this, and
the permission-matrix tests are generated from this registry.

resource:
  user          any signed-in person; no project involved
  global_admin  global Admins only
  project       path parameter `key`
  issue         path parameter `issue_key` (for example MKT-42)
  comment       path parameter `comment_id`
  attachment    path parameter `attachment_id`
  status        path parameters `key` and `status_id`
  label         path parameters `key` and `label_id`
  sprint        path parameters `key` and `sprint_id`
  phase, task_list, time_log, page, field, rule, meeting, request_type
                path parameter `key` and the matching `<name>_id`
  portal_desk   path parameter `key`: a service desk project open to every signed-in person
  portal_ticket path parameter `issue_key`: a ticket the signed-in person raised
  portal_attachment
                path parameter `attachment_id`: a file the person uploaded, or one on their
                ticket that is not on an internal note

capability:
  "ai"          the optional Meetings and AI feature. On top of the role, the person must
                be a global Admin or have been named by one on the People screen.

Requester (portal-only) accounts may use only the actions marked `allow_requester` (some
signed-in-person actions and every portal action); everything else answers 403.
"""

from __future__ import annotations

from dataclasses import dataclass
from typing import Literal

Resource = Literal[
    "user", "global_admin", "project", "issue", "comment", "attachment", "status", "label",
    "sprint", "phase", "task_list", "time_log", "page", "field", "rule", "meeting",
    "calendar_event", "request_type", "portal_desk", "portal_ticket", "portal_attachment",
]  # fmt: skip
Capability = Literal["ai"]
Role = Literal["viewer", "member", "admin"]
ROLE_RANK: dict[str, int] = {"viewer": 1, "member": 2, "admin": 3}
PROJECT_RESOURCES = frozenset(
    {
        "project", "issue", "comment", "attachment", "status", "label", "sprint",
        "phase", "task_list", "time_log", "page", "field", "rule", "meeting",
        "calendar_event", "request_type",
    }
)  # fmt: skip
# Open to the ticket's requester (or any signed-in person for a desk); membership plays no part.
PORTAL_RESOURCES = frozenset({"portal_desk", "portal_ticket", "portal_attachment"})


@dataclass(frozen=True)
class Action:
    name: str
    resource: Resource
    min_role: Role | None = None
    write: bool = False
    allow_archived: bool = False  # only for "unarchive"
    capability: Capability | None = None
    allow_requester: bool = False  # portal-only requester accounts may use it


def _user(name: str, *, write: bool = False, requester: bool = False) -> Action:
    return Action(name, "user", None, write, allow_requester=requester)


def _admin(name: str, *, write: bool = False) -> Action:
    return Action(name, "global_admin", None, write)


def _read(name: str, resource: Resource) -> Action:
    return Action(name, resource, "viewer", False)


def _member(name: str, resource: Resource) -> Action:
    return Action(name, resource, "member", True)


def _project_admin(name: str, resource: Resource, *, write: bool = True) -> Action:
    return Action(name, resource, "admin", write)


def _ai(name: str, resource: Resource, *, write: bool = True) -> Action:
    """A project member who may also use Meetings and AI."""
    return Action(name, resource, "member", write, capability="ai")


def _portal(name: str, resource: Resource, *, write: bool = False) -> Action:
    return Action(name, resource, None, write, allow_requester=True)


_ALL: tuple[Action, ...] = (
    # Signed-in person, no project. Requester (portal-only) accounts may use the ones marked
    # requester=True and the portal actions, nothing else.
    _user("auth.me", requester=True),
    _user("auth.session", requester=True),
    _user("auth.activity", write=True, requester=True),
    _user("auth.logout", write=True, requester=True),
    _user("auth.change_password", write=True, requester=True),
    _user("users.list"),
    _user("prefs.read", requester=True),
    _user("prefs.update", write=True, requester=True),
    _user("projects.list"),
    _user("templates.list"),
    _user("markdown.preview", write=True, requester=True),
    _user("search.run"),
    _user("mywork.read"),
    _user("saved_filters.list"),
    _user("saved_filters.create", write=True),
    _user("saved_filters.update", write=True),
    _user("saved_filters.delete", write=True),
    _user("notifications.list", requester=True),
    _user("notifications.mark_read", write=True, requester=True),
    _user("home.read"),
    _user("timesheet.read"),
    _user("approvals.read"),
    _user("project_groups.list"),
    _user("project_templates.list"),
    _user("teams.list"),
    _user("reports.projects"),
    _user("reports.projects_export"),
    _user("reports.time"),
    _user("reports.time_export"),
    # Support operations (docs/support-operations.md): staff only, never requesters.
    _user("clients.list"),
    _user("support.overview"),
    _user("support.desks"),
    _user("support.client_tickets"),
    _user("support.sla_report"),
    _user("support.time_report"),
    # Global admin
    _admin("projects.create", write=True),
    _admin("admin.users.list"),
    _admin("admin.users.update", write=True),
    _admin("admin.users.reset_link", write=True),
    _admin("admin.users.clear_lock", write=True),
    _admin("admin.invites.list"),
    _admin("admin.invites.create", write=True),
    _admin("admin.invites.revoke", write=True),
    _admin("admin.status.read"),
    _admin("admin.status.test_email", write=True),
    _admin("admin.export"),
    _admin("admin.adoption"),
    _admin("admin.audit"),
    _admin("project_groups.create", write=True),
    _admin("teams.create", write=True),
    _admin("teams.update", write=True),
    _admin("teams.delete", write=True),
    _admin("admin.integrations.read"),
    _admin("admin.integrations.update", write=True),
    _admin("admin.integrations.limits", write=True),
    _admin("admin.integrations.remove", write=True),
    _admin("admin.integrations.test", write=True),
    _admin("admin.clients.list"),
    _admin("admin.clients.create", write=True),
    _admin("admin.clients.update", write=True),
    # Project
    _read("project.read", "project"),
    _project_admin("project.update", "project"),
    _project_admin("project.archive", "project"),
    Action("project.unarchive", "project", "admin", True, allow_archived=True),
    _read("members.list", "project"),
    _project_admin("members.update", "project"),
    _project_admin("members.remove", "project"),
    _read("statuses.list", "project"),
    _project_admin("statuses.create", "project"),
    _project_admin("statuses.reorder", "project"),
    _project_admin("statuses.update", "status"),
    _project_admin("statuses.delete", "status"),
    _read("labels.list", "project"),
    _project_admin("labels.create", "project"),
    _project_admin("labels.update", "label"),
    _project_admin("labels.delete", "label"),
    _read("issues.list", "project"),
    _member("issues.create", "project"),
    _read("board.read", "project"),
    _member("uploads.create", "project"),
    _read("stats.read", "project"),
    _project_admin("project.export", "project", write=False),
    _read("reports.status", "project"),
    _project_admin("reports.status_export", "project", write=False),
    _read("sprints.list", "project"),
    _project_admin("sprints.create", "project"),
    _project_admin("sprints.update", "sprint"),
    _project_admin("sprints.start", "sprint"),
    _project_admin("sprints.complete", "sprint"),
    _project_admin("sprints.delete", "sprint"),
    _read("outline.read", "project"),
    # Shared calendar entries (F-03): members add them; the author or a project admin edits.
    _member("events.create", "project"),
    _member("events.update", "calendar_event"),
    _member("events.delete", "calendar_event"),
    _project_admin("phases.create", "project"),
    _project_admin("phases.update", "phase"),
    _project_admin("phases.delete", "phase"),
    _member("task_lists.create", "project"),
    _member("task_lists.update", "task_list"),
    _project_admin("task_lists.delete", "task_list"),
    _read("documents.list", "project"),
    _read("pages.list", "project"),
    _member("pages.create", "project"),
    _read("pages.read", "page"),
    _member("pages.update", "page"),
    _project_admin("pages.delete", "page"),
    _read("fields.list", "project"),
    _project_admin("fields.create", "project"),
    _project_admin("fields.update", "field"),
    _project_admin("fields.delete", "field"),
    _read("rules.list", "project"),
    _project_admin("rules.create", "project"),
    _project_admin("rules.update", "rule"),
    _project_admin("rules.delete", "rule"),
    _project_admin("members.add_team", "project"),
    # Meetings and AI (optional feature; every action needs the "ai" capability)
    _ai("meetings.list", "project", write=False),
    _ai("meetings.create", "project"),
    _ai("meeting.read", "meeting", write=False),
    _ai("meeting.audio", "meeting", write=False),
    _ai("meeting.upload", "meeting"),
    _ai("meeting.finish", "meeting"),
    _ai("meeting.retry", "meeting"),
    _ai("meeting.delete", "meeting"),
    _ai("meeting.proposal_update", "meeting"),
    _ai("meeting.proposal_accept", "meeting"),
    _ai("meeting.proposal_drop", "meeting"),
    _ai("meeting.proposal_restore", "meeting"),
    _ai("issue.ai_description", "issue"),
    _ai("issue.ai_subtasks", "issue"),
    # Service desk (ticketing portal), agent side
    _read("service_desk.read", "project"),
    _project_admin("service_desk.update", "project"),
    _project_admin("request_types.create", "project"),
    _project_admin("request_types.update", "request_type"),
    _project_admin("request_types.delete", "request_type"),
    _read("queue.read", "project"),
    # Time logs (owner rules in services: people change their own until approved)
    _member("time_logs.update", "time_log"),
    _member("time_logs.delete", "time_log"),
    _project_admin("time_logs.approve", "time_log"),
    _project_admin("time_logs.reject", "time_log"),
    # Issue
    _read("issue.read", "issue"),
    _read("issue.history", "issue"),
    _member("issue.update", "issue"),
    _member("issue.move", "issue"),
    _project_admin("issue.delete", "issue"),
    _project_admin("issue.restore", "issue"),
    _read("comments.list", "issue"),
    _member("comments.create", "issue"),
    _read("issue.attachments.list", "issue"),
    _member("issue.attachments.add", "issue"),
    _member("issue.dependencies.add", "issue"),
    _member("issue.dependencies.remove", "issue"),
    _read("issue.time_logs.list", "issue"),
    _member("issue.time_logs.add", "issue"),
    _member("issue.time_logs.set_day", "issue"),
    _member("issue.follow", "issue"),
    _member("issue.unfollow", "issue"),
    _member("ticket.update", "issue"),
    # Comment (owner rules in services: authors edit their own; admins may delete any)
    _member("comment.update", "comment"),
    _member("comment.delete", "comment"),
    # Attachment (staged files are visible only to the uploader)
    _read("attachment.read", "attachment"),
    _member("attachment.delete", "attachment"),
    # Ticketing portal, requester side: any signed-in person, staff or requester account.
    _user("portal.desks.list", requester=True),
    _user("portal.tickets.list", requester=True),
    _portal("portal.tickets.create", "portal_desk", write=True),
    _portal("portal.uploads.create", "portal_desk", write=True),
    _portal("portal.ticket.read", "portal_ticket"),
    _portal("portal.ticket.comment", "portal_ticket", write=True),
    _portal("portal.ticket.resolve", "portal_ticket", write=True),
    _portal("portal.ticket.rate", "portal_ticket", write=True),
    _portal("portal.attachment.read", "portal_attachment"),
)

ACTIONS: dict[str, Action] = {action.name: action for action in _ALL}
assert len(ACTIONS) == len(_ALL), "duplicate action names"
