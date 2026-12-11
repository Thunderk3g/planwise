"""Ticketing portal: service desks, request types, tickets, portal-only requester accounts and
internal notes (docs/ticketing.md).

Revision ID: 0008
Revises: 0007
Create Date: 2026-12-11

Additive only. The DDL is the same as the .NET release's 0008_ticketing_portal.sql, so a
database migrated by either release can be adopted by the other.
"""

from collections.abc import Sequence

from alembic import op

revision: str = "0008"
down_revision: str | None = "0007"
branch_labels: str | Sequence[str] | None = None
depends_on: str | Sequence[str] | None = None

SQL = """\
-- Ticketing portal: service desks, request types, tickets, portal-only requester accounts
-- and internal notes. Additive only (architecture.md: migrations are additive once installed).

-- People who only raise tickets sign in to the portal and never see the internal app.
ALTER TABLE users ADD COLUMN account_type TEXT DEFAULT 'staff' NOT NULL;
ALTER TABLE users ADD CONSTRAINT ck_users_account_type CHECK (account_type IN ('staff', 'requester'));
ALTER TABLE invites ADD COLUMN account_type TEXT DEFAULT 'staff' NOT NULL;
ALTER TABLE invites ADD CONSTRAINT ck_invites_account_type CHECK (account_type IN ('staff', 'requester'));
-- A requester account is never a project member or a global admin.
ALTER TABLE invites ADD CONSTRAINT ck_invites_requester_plain CHECK (
    account_type = 'staff' OR (project_id IS NULL AND make_admin = false)
);

-- A project becomes a service desk: it appears in the portal and receives tickets.
ALTER TABLE projects ADD COLUMN service_desk_enabled BOOLEAN DEFAULT false NOT NULL;
ALTER TABLE projects ADD COLUMN portal_intro TEXT DEFAULT '' NOT NULL;

-- Internal notes are comments that requesters never see.
ALTER TABLE comments ADD COLUMN is_internal BOOLEAN DEFAULT false NOT NULL;

CREATE TABLE request_types (
    id UUID DEFAULT gen_random_uuid() NOT NULL,
    project_id UUID NOT NULL,
    name TEXT NOT NULL,
    description TEXT DEFAULT '' NOT NULL,
    form_hint TEXT DEFAULT '' NOT NULL,
    default_priority SMALLINT DEFAULT 3 NOT NULL,
    first_response_hours INTEGER,
    resolution_hours INTEGER,
    default_assignee_id UUID,
    position INTEGER DEFAULT 0 NOT NULL,
    is_active BOOLEAN DEFAULT true NOT NULL,
    created_at TIMESTAMP WITH TIME ZONE DEFAULT now() NOT NULL,
    updated_at TIMESTAMP WITH TIME ZONE DEFAULT now() NOT NULL,
    CONSTRAINT pk_request_types PRIMARY KEY (id),
    CONSTRAINT uq_request_types_project_id_id UNIQUE (project_id, id),
    CONSTRAINT fk_request_types_project_id_projects FOREIGN KEY (project_id) REFERENCES projects (id),
    CONSTRAINT fk_request_types_default_assignee_id_users FOREIGN KEY (default_assignee_id) REFERENCES users (id) ON DELETE SET NULL,
    CONSTRAINT ck_request_types_priority CHECK (default_priority BETWEEN 1 AND 5),
    CONSTRAINT ck_request_types_first_response CHECK (first_response_hours IS NULL OR first_response_hours BETWEEN 1 AND 8760),
    CONSTRAINT ck_request_types_resolution CHECK (resolution_hours IS NULL OR resolution_hours BETWEEN 1 AND 8760)
);
CREATE UNIQUE INDEX uq_request_types_project_id_lower_name ON request_types (project_id, lower(name));

-- One row per ticket. The ticket itself is an issue in the service desk project, so agents
-- work it with every normal tool (board, list, assignee, status, history).
CREATE TABLE tickets (
    issue_id UUID NOT NULL,
    project_id UUID NOT NULL,
    request_type_id UUID,
    requester_id UUID NOT NULL,
    first_response_due_at TIMESTAMP WITH TIME ZONE,
    resolution_due_at TIMESTAMP WITH TIME ZONE,
    first_responded_at TIMESTAMP WITH TIME ZONE,
    waiting_on TEXT DEFAULT 'agent' NOT NULL,
    last_public_activity_at TIMESTAMP WITH TIME ZONE DEFAULT now() NOT NULL,
    satisfaction SMALLINT,
    satisfaction_comment TEXT DEFAULT '' NOT NULL,
    rated_at TIMESTAMP WITH TIME ZONE,
    created_at TIMESTAMP WITH TIME ZONE DEFAULT now() NOT NULL,
    updated_at TIMESTAMP WITH TIME ZONE DEFAULT now() NOT NULL,
    CONSTRAINT pk_tickets PRIMARY KEY (issue_id),
    CONSTRAINT fk_tickets_project_id_issue_id_issues FOREIGN KEY (project_id, issue_id) REFERENCES issues (project_id, id),
    CONSTRAINT fk_tickets_project_id_request_type_id_request_types FOREIGN KEY (project_id, request_type_id)
        REFERENCES request_types (project_id, id) ON DELETE SET NULL (request_type_id),
    CONSTRAINT fk_tickets_requester_id_users FOREIGN KEY (requester_id) REFERENCES users (id),
    CONSTRAINT ck_tickets_waiting_on CHECK (waiting_on IN ('agent', 'requester')),
    CONSTRAINT ck_tickets_satisfaction CHECK (satisfaction IS NULL OR satisfaction BETWEEN 1 AND 5)
);
CREATE INDEX ix_tickets_requester_id ON tickets (requester_id);
CREATE INDEX ix_tickets_project_id ON tickets (project_id);
CREATE INDEX ix_tickets_request_type_id ON tickets (request_type_id);
"""


def upgrade() -> None:
    op.execute(SQL)


def downgrade() -> None:
    raise NotImplementedError("Planwise rolls forward only (architecture.md 9.3)")
