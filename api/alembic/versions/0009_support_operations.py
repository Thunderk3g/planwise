"""Support operations: clients, support levels L1-L3 with their own SLA targets, escalation
contacts and the data behind the support reports (docs/support-operations.md).

Revision ID: 0009
Revises: 0008
Create Date: 2026-12-11

Additive only. The DDL is the same as the .NET release's 0009_support_operations.sql, so a
database migrated by either release can be adopted by the other.
"""

from collections.abc import Sequence

from alembic import op

revision: str = "0009"
down_revision: str | None = "0008"
branch_labels: str | Sequence[str] | None = None
depends_on: str | Sequence[str] | None = None

SQL = """\
-- Support operations (docs/support-operations.md): clients, support levels L1-L3 with their own
-- SLA targets, escalation contacts, and the data behind the support reports. Additive only.

-- A client is a company the team supports. Requesters, projects and tickets can belong to one.
CREATE TABLE clients (
    id UUID DEFAULT gen_random_uuid() NOT NULL,
    name TEXT NOT NULL,
    is_active BOOLEAN DEFAULT true NOT NULL,
    created_at TIMESTAMP WITH TIME ZONE DEFAULT now() NOT NULL,
    updated_at TIMESTAMP WITH TIME ZONE DEFAULT now() NOT NULL,
    CONSTRAINT pk_clients PRIMARY KEY (id),
    CONSTRAINT ck_clients_name CHECK (length(btrim(name)) BETWEEN 1 AND 120)
);
CREATE UNIQUE INDEX uq_clients_lower_name ON clients (lower(name));

ALTER TABLE users ADD COLUMN client_id UUID;
ALTER TABLE users ADD CONSTRAINT fk_users_client_id_clients FOREIGN KEY (client_id) REFERENCES clients (id) ON DELETE SET NULL;
CREATE INDEX ix_users_client_id ON users (client_id);

ALTER TABLE invites ADD COLUMN client_id UUID;
ALTER TABLE invites ADD CONSTRAINT fk_invites_client_id_clients FOREIGN KEY (client_id) REFERENCES clients (id) ON DELETE SET NULL;

-- The client an implementation project is for (time on it counts as implementation work).
ALTER TABLE projects ADD COLUMN client_id UUID;
ALTER TABLE projects ADD CONSTRAINT fk_projects_client_id_clients FOREIGN KEY (client_id) REFERENCES clients (id) ON DELETE SET NULL;
CREATE INDEX ix_projects_client_id ON projects (client_id);

-- Support levels. A request type gives a new ticket its level; agents can change it.
ALTER TABLE request_types ADD COLUMN default_level TEXT DEFAULT 'L1' NOT NULL;
ALTER TABLE request_types ADD CONSTRAINT ck_request_types_default_level CHECK (default_level IN ('L1', 'L2', 'L3'));

-- SLA targets per level for one service desk. A missing row or a null target falls back to the
-- request type's own hours.
CREATE TABLE support_levels (
    project_id UUID NOT NULL,
    level TEXT NOT NULL,
    first_response_hours INTEGER,
    resolution_hours INTEGER,
    updated_at TIMESTAMP WITH TIME ZONE DEFAULT now() NOT NULL,
    CONSTRAINT pk_support_levels PRIMARY KEY (project_id, level),
    CONSTRAINT fk_support_levels_project_id_projects FOREIGN KEY (project_id) REFERENCES projects (id) ON DELETE CASCADE,
    CONSTRAINT ck_support_levels_level CHECK (level IN ('L1', 'L2', 'L3')),
    CONSTRAINT ck_support_levels_first_response CHECK (first_response_hours IS NULL OR first_response_hours BETWEEN 1 AND 8760),
    CONSTRAINT ck_support_levels_resolution CHECK (resolution_hours IS NULL OR resolution_hours BETWEEN 1 AND 8760)
);

ALTER TABLE tickets ADD COLUMN client_id UUID;
ALTER TABLE tickets ADD CONSTRAINT fk_tickets_client_id_clients FOREIGN KEY (client_id) REFERENCES clients (id) ON DELETE SET NULL;
ALTER TABLE tickets ADD COLUMN level TEXT DEFAULT 'L1' NOT NULL;
ALTER TABLE tickets ADD CONSTRAINT ck_tickets_level CHECK (level IN ('L1', 'L2', 'L3'));
CREATE INDEX ix_tickets_client_id ON tickets (client_id);

-- Senior people told when a ticket on this desk misses an SLA target.
CREATE TABLE escalation_contacts (
    project_id UUID NOT NULL,
    user_id UUID NOT NULL,
    created_at TIMESTAMP WITH TIME ZONE DEFAULT now() NOT NULL,
    CONSTRAINT pk_escalation_contacts PRIMARY KEY (project_id, user_id),
    CONSTRAINT fk_escalation_contacts_project_id_projects FOREIGN KEY (project_id) REFERENCES projects (id) ON DELETE CASCADE,
    CONSTRAINT fk_escalation_contacts_user_id_users FOREIGN KEY (user_id) REFERENCES users (id) ON DELETE CASCADE
);
CREATE INDEX ix_escalation_contacts_user_id ON escalation_contacts (user_id);
"""


def upgrade() -> None:
    op.execute(SQL)


def downgrade() -> None:
    raise NotImplementedError("Planwise rolls forward only (architecture.md 9.3)")
