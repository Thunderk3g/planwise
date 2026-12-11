"""Import every model here so Alembic sees the full metadata."""

from app.models.base import Base
from app.models.calendar import CalendarEvent
from app.models.extras import CustomField, IssueFollower, Page, Team, TeamMember, WorkflowRule
from app.models.issue import Attachment, Comment, Issue, IssueEvent, IssueLabel
from app.models.job_run import JobRun
from app.models.meeting import (
    AiUsage,
    IntegrationSetting,
    Meeting,
    MeetingPiece,
    MeetingProposal,
)
from app.models.notification import Notification, SavedFilter
from app.models.planning import IssueDependency, Phase, TaskList, TimeLog
from app.models.project import Label, Project, ProjectGroup, ProjectMember, Sprint, Status
from app.models.support import Client, EscalationContact, SupportLevel
from app.models.ticket import RequestType, Ticket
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
    "AiUsage",
    "Attachment",
    "AuditEvent",
    "Base",
    "CalendarEvent",
    "Client",
    "Comment",
    "CustomField",
    "EscalationContact",
    "IntegrationSetting",
    "Invite",
    "Issue",
    "IssueDependency",
    "IssueEvent",
    "IssueFollower",
    "IssueLabel",
    "JobRun",
    "Label",
    "Meeting",
    "MeetingPiece",
    "MeetingProposal",
    "Notification",
    "NotificationPref",
    "Page",
    "PasswordReset",
    "Phase",
    "Project",
    "ProjectGroup",
    "ProjectMember",
    "RequestType",
    "SavedFilter",
    "Sprint",
    "Status",
    "SupportLevel",
    "TaskList",
    "Team",
    "TeamMember",
    "Ticket",
    "TimeLog",
    "User",
    "UserActivityDay",
    "UserSession",
    "WorkflowRule",
]
