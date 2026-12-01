"""Import every model here so Alembic sees the full metadata."""

from app.models.base import Base
from app.models.issue import Attachment, Comment, Issue, IssueEvent, IssueLabel
from app.models.job_run import JobRun
from app.models.notification import Notification, SavedFilter
from app.models.project import Label, Project, ProjectMember, Sprint, Status
from app.models.user import (
    AuditEvent,
    Invite,
    NotificationPref,
    PasswordReset,
    User,
    UserActivityDay,
    UserSession,
)

__all__ = [
    "Attachment",
    "AuditEvent",
    "Base",
    "Comment",
    "Invite",
    "Issue",
    "IssueEvent",
    "IssueLabel",
    "JobRun",
    "Label",
    "Notification",
    "NotificationPref",
    "PasswordReset",
    "Project",
    "ProjectMember",
    "SavedFilter",
    "Sprint",
    "Status",
    "User",
    "UserActivityDay",
    "UserSession",
]
