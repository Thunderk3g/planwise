"""Indexes for 100 to 200 people: home page, projects list, activity log, repeats lookup
(docs/scaling.md).

Revision ID: 0010
Revises: 0009
Create Date: 2026-12-11

The DDL is the same as the .NET release's 0010_performance_indexes.sql, so a database migrated
by either release can be adopted by the other.
"""

from collections.abc import Sequence

from alembic import op

revision: str = "0010"
down_revision: str | None = "0009"
branch_labels: str | Sequence[str] | None = None
depends_on: str | Sequence[str] | None = None

SQL = """\
-- Indexes for 100 to 200 people (docs/scaling.md). Each one was measured on a database with
-- 50,000 items, 20,000 tickets and 300,000 time entries. Additive, apart from one index that the
-- first one below makes redundant.

-- Home page "recent changes".
CREATE INDEX ix_issue_events_project_id_created_at ON issue_events (project_id, created_at DESC);
DROP INDEX ix_issue_events_project_id;

-- Per-project counts on the home page and the projects list.
CREATE INDEX ix_issues_live_project_status ON issues (project_id, status_id) INCLUDE (id) WHERE deleted_at IS NULL;

-- Home page weekly figures.
CREATE INDEX ix_issues_created_at ON issues (created_at);
CREATE INDEX ix_issues_resolved_at ON issues (resolved_at) WHERE resolved_at IS NOT NULL;

-- Home page hours.
CREATE INDEX ix_time_logs_project_id_log_date ON time_logs (project_id, log_date) INCLUDE (hours, approval);

-- Admin activity log.
CREATE INDEX ix_issue_events_created_at ON issue_events (created_at);
CREATE INDEX ix_time_logs_created_at ON time_logs (created_at);
CREATE INDEX ix_time_logs_decided_at ON time_logs (decided_at) WHERE decided_at IS NOT NULL;

-- "Repeats" lookup on boards and outlines.
CREATE INDEX ix_issue_events_repeat ON issue_events (issue_id) WHERE field = 'repeat';
"""


def upgrade() -> None:
    op.execute(SQL)


def downgrade() -> None:
    raise NotImplementedError("Planwise rolls forward only (architecture.md 9.3)")
