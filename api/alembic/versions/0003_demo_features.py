"""Demo features: project groups, owners and dates, phases, task lists, sub-tasks, task
dependencies, time logs, teams, pages, followers, custom fields and workflow rules.

Revision ID: 0003
Revises: 0002
Create Date: 2026-12-03

Additive only: new tables, and new nullable or defaulted columns on projects and issues.
"""

from collections.abc import Sequence

import sqlalchemy as sa
from sqlalchemy.dialects import postgresql

from alembic import op

revision: str = "0003"
down_revision: str | None = "0002"
branch_labels: str | Sequence[str] | None = None
depends_on: str | Sequence[str] | None = None


def upgrade() -> None:
    op.create_table(
        "project_groups",
        sa.Column("id", sa.UUID(), server_default=sa.text("gen_random_uuid()"), nullable=False),
        sa.Column("name", sa.Text(), nullable=False),
        sa.Column(
            "created_at",
            sa.DateTime(timezone=True),
            server_default=sa.text("now()"),
            nullable=False,
        ),
        sa.PrimaryKeyConstraint("id", name=op.f("pk_project_groups")),
    )
    op.create_index(
        "uq_project_groups_lower_name",
        "project_groups",
        [sa.literal_column("lower(name)")],
        unique=True,
    )
    op.create_table(
        "teams",
        sa.Column("id", sa.UUID(), server_default=sa.text("gen_random_uuid()"), nullable=False),
        sa.Column("name", sa.Text(), nullable=False),
        sa.Column("description", sa.Text(), server_default=sa.text("''"), nullable=False),
        sa.Column(
            "created_at",
            sa.DateTime(timezone=True),
            server_default=sa.text("now()"),
            nullable=False,
        ),
        sa.PrimaryKeyConstraint("id", name=op.f("pk_teams")),
    )
    op.create_index("uq_teams_lower_name", "teams", [sa.literal_column("lower(name)")], unique=True)
    op.create_table(
        "team_members",
        sa.Column("team_id", sa.UUID(), nullable=False),
        sa.Column("user_id", sa.UUID(), nullable=False),
        sa.ForeignKeyConstraint(
            ["team_id"],
            ["teams.id"],
            name=op.f("fk_team_members_team_id_teams"),
            ondelete="CASCADE",
        ),
        sa.ForeignKeyConstraint(
            ["user_id"],
            ["users.id"],
            name=op.f("fk_team_members_user_id_users"),
            ondelete="CASCADE",
        ),
        sa.PrimaryKeyConstraint("team_id", "user_id", name=op.f("pk_team_members")),
    )
    op.create_index(op.f("ix_team_members_user_id"), "team_members", ["user_id"], unique=False)
    op.create_table(
        "custom_fields",
        sa.Column("id", sa.UUID(), server_default=sa.text("gen_random_uuid()"), nullable=False),
        sa.Column("project_id", sa.UUID(), nullable=False),
        sa.Column("name", sa.Text(), nullable=False),
        sa.Column("kind", sa.Text(), server_default=sa.text("'text'"), nullable=False),
        sa.Column(
            "options",
            postgresql.JSONB(astext_type=sa.Text()),
            server_default=sa.text("'[]'::jsonb"),
            nullable=False,
        ),
        sa.Column("position", sa.Integer(), server_default=sa.text("0"), nullable=False),
        sa.Column(
            "created_at",
            sa.DateTime(timezone=True),
            server_default=sa.text("now()"),
            nullable=False,
        ),
        sa.CheckConstraint(
            "kind IN ('text', 'number', 'date', 'select')", name=op.f("ck_custom_fields_kind")
        ),
        sa.ForeignKeyConstraint(
            ["project_id"], ["projects.id"], name=op.f("fk_custom_fields_project_id_projects")
        ),
        sa.PrimaryKeyConstraint("id", name=op.f("pk_custom_fields")),
        sa.UniqueConstraint("project_id", "id", name=op.f("uq_custom_fields_project_id_id")),
    )
    op.create_index(
        "uq_custom_fields_project_id_lower_name",
        "custom_fields",
        ["project_id", sa.literal_column("lower(name)")],
        unique=True,
    )
    op.create_table(
        "pages",
        sa.Column("id", sa.UUID(), server_default=sa.text("gen_random_uuid()"), nullable=False),
        sa.Column("project_id", sa.UUID(), nullable=False),
        sa.Column("title", sa.Text(), nullable=False),
        sa.Column("body_md", sa.Text(), server_default=sa.text("''"), nullable=False),
        sa.Column("created_by", sa.UUID(), nullable=True),
        sa.Column("updated_by", sa.UUID(), nullable=True),
        sa.Column(
            "created_at",
            sa.DateTime(timezone=True),
            server_default=sa.text("now()"),
            nullable=False,
        ),
        sa.Column(
            "updated_at",
            sa.DateTime(timezone=True),
            server_default=sa.text("now()"),
            nullable=False,
        ),
        sa.ForeignKeyConstraint(
            ["created_by"], ["users.id"], name=op.f("fk_pages_created_by_users")
        ),
        sa.ForeignKeyConstraint(
            ["project_id"], ["projects.id"], name=op.f("fk_pages_project_id_projects")
        ),
        sa.ForeignKeyConstraint(
            ["updated_by"], ["users.id"], name=op.f("fk_pages_updated_by_users")
        ),
        sa.PrimaryKeyConstraint("id", name=op.f("pk_pages")),
        sa.UniqueConstraint("project_id", "id", name=op.f("uq_pages_project_id_id")),
    )
    op.create_index(op.f("ix_pages_project_id"), "pages", ["project_id"], unique=False)
    op.create_table(
        "phases",
        sa.Column("id", sa.UUID(), server_default=sa.text("gen_random_uuid()"), nullable=False),
        sa.Column("project_id", sa.UUID(), nullable=False),
        sa.Column("name", sa.Text(), nullable=False),
        sa.Column("owner_id", sa.UUID(), nullable=True),
        sa.Column("start_date", sa.Date(), nullable=True),
        sa.Column("end_date", sa.Date(), nullable=True),
        sa.Column("position", sa.Integer(), server_default=sa.text("0"), nullable=False),
        sa.Column(
            "created_at",
            sa.DateTime(timezone=True),
            server_default=sa.text("now()"),
            nullable=False,
        ),
        sa.Column(
            "updated_at",
            sa.DateTime(timezone=True),
            server_default=sa.text("now()"),
            nullable=False,
        ),
        sa.ForeignKeyConstraint(["owner_id"], ["users.id"], name=op.f("fk_phases_owner_id_users")),
        sa.ForeignKeyConstraint(
            ["project_id"], ["projects.id"], name=op.f("fk_phases_project_id_projects")
        ),
        sa.PrimaryKeyConstraint("id", name=op.f("pk_phases")),
        sa.UniqueConstraint("project_id", "id", name=op.f("uq_phases_project_id_id")),
    )
    op.create_index(op.f("ix_phases_project_id"), "phases", ["project_id"], unique=False)
    op.create_table(
        "workflow_rules",
        sa.Column("id", sa.UUID(), server_default=sa.text("gen_random_uuid()"), nullable=False),
        sa.Column("project_id", sa.UUID(), nullable=False),
        sa.Column("name", sa.Text(), nullable=False),
        sa.Column("trigger", sa.Text(), nullable=False),
        sa.Column("to_status_id", sa.Uuid(), nullable=True),
        sa.Column("action", sa.Text(), nullable=False),
        sa.Column("action_user_id", sa.UUID(), nullable=True),
        sa.Column("action_priority", sa.SmallInteger(), nullable=True),
        sa.Column("is_active", sa.Boolean(), server_default=sa.text("true"), nullable=False),
        sa.Column("created_by", sa.UUID(), nullable=True),
        sa.Column(
            "created_at",
            sa.DateTime(timezone=True),
            server_default=sa.text("now()"),
            nullable=False,
        ),
        sa.Column(
            "updated_at",
            sa.DateTime(timezone=True),
            server_default=sa.text("now()"),
            nullable=False,
        ),
        sa.CheckConstraint(
            "action IN ('notify_user', 'assign_user', 'set_priority')",
            name=op.f("ck_workflow_rules_action"),
        ),
        sa.CheckConstraint(
            "trigger IN ('created', 'status_changed')", name=op.f("ck_workflow_rules_trigger")
        ),
        sa.ForeignKeyConstraint(
            ["action_user_id"], ["users.id"], name=op.f("fk_workflow_rules_action_user_id_users")
        ),
        sa.ForeignKeyConstraint(
            ["created_by"], ["users.id"], name=op.f("fk_workflow_rules_created_by_users")
        ),
        sa.ForeignKeyConstraint(
            ["project_id"], ["projects.id"], name=op.f("fk_workflow_rules_project_id_projects")
        ),
        sa.PrimaryKeyConstraint("id", name=op.f("pk_workflow_rules")),
        sa.UniqueConstraint("project_id", "id", name=op.f("uq_workflow_rules_project_id_id")),
    )
    op.create_index(
        op.f("ix_workflow_rules_project_id"), "workflow_rules", ["project_id"], unique=False
    )
    op.create_table(
        "task_lists",
        sa.Column("id", sa.UUID(), server_default=sa.text("gen_random_uuid()"), nullable=False),
        sa.Column("project_id", sa.UUID(), nullable=False),
        sa.Column("phase_id", sa.Uuid(), nullable=True),
        sa.Column("name", sa.Text(), nullable=False),
        sa.Column("position", sa.Integer(), server_default=sa.text("0"), nullable=False),
        sa.Column(
            "created_at",
            sa.DateTime(timezone=True),
            server_default=sa.text("now()"),
            nullable=False,
        ),
        sa.Column(
            "updated_at",
            sa.DateTime(timezone=True),
            server_default=sa.text("now()"),
            nullable=False,
        ),
        sa.ForeignKeyConstraint(
            ["project_id", "phase_id"],
            ["phases.project_id", "phases.id"],
            name=op.f("fk_task_lists_project_id_phase_id_phases"),
        ),
        sa.ForeignKeyConstraint(
            ["project_id"], ["projects.id"], name=op.f("fk_task_lists_project_id_projects")
        ),
        sa.PrimaryKeyConstraint("id", name=op.f("pk_task_lists")),
        sa.UniqueConstraint("project_id", "id", name=op.f("uq_task_lists_project_id_id")),
    )
    op.create_index(op.f("ix_task_lists_phase_id"), "task_lists", ["phase_id"], unique=False)
    op.create_index(op.f("ix_task_lists_project_id"), "task_lists", ["project_id"], unique=False)
    op.create_table(
        "issue_dependencies",
        sa.Column("project_id", sa.Uuid(), nullable=False),
        sa.Column("predecessor_id", sa.Uuid(), nullable=False),
        sa.Column("successor_id", sa.Uuid(), nullable=False),
        sa.Column(
            "created_at",
            sa.DateTime(timezone=True),
            server_default=sa.text("now()"),
            nullable=False,
        ),
        sa.CheckConstraint(
            "predecessor_id <> successor_id", name=op.f("ck_issue_dependencies_not_self")
        ),
        sa.ForeignKeyConstraint(
            ["project_id", "predecessor_id"],
            ["issues.project_id", "issues.id"],
            name="fk_issue_dependencies_predecessor_issues",
        ),
        sa.ForeignKeyConstraint(
            ["project_id", "successor_id"],
            ["issues.project_id", "issues.id"],
            name="fk_issue_dependencies_successor_issues",
        ),
        sa.PrimaryKeyConstraint(
            "predecessor_id", "successor_id", name=op.f("pk_issue_dependencies")
        ),
    )
    op.create_index(
        op.f("ix_issue_dependencies_project_id"), "issue_dependencies", ["project_id"], unique=False
    )
    op.create_index(
        op.f("ix_issue_dependencies_successor_id"),
        "issue_dependencies",
        ["successor_id"],
        unique=False,
    )
    op.create_table(
        "issue_followers",
        sa.Column("project_id", sa.Uuid(), nullable=False),
        sa.Column("issue_id", sa.Uuid(), nullable=False),
        sa.Column("user_id", sa.UUID(), nullable=False),
        sa.Column(
            "created_at",
            sa.DateTime(timezone=True),
            server_default=sa.text("now()"),
            nullable=False,
        ),
        sa.ForeignKeyConstraint(
            ["project_id", "issue_id"],
            ["issues.project_id", "issues.id"],
            name=op.f("fk_issue_followers_project_id_issue_id_issues"),
        ),
        sa.ForeignKeyConstraint(
            ["user_id"],
            ["users.id"],
            name=op.f("fk_issue_followers_user_id_users"),
            ondelete="CASCADE",
        ),
        sa.PrimaryKeyConstraint("issue_id", "user_id", name=op.f("pk_issue_followers")),
    )
    op.create_index(
        op.f("ix_issue_followers_user_id"), "issue_followers", ["user_id"], unique=False
    )
    op.create_table(
        "time_logs",
        sa.Column("id", sa.UUID(), server_default=sa.text("gen_random_uuid()"), nullable=False),
        sa.Column("project_id", sa.UUID(), nullable=False),
        sa.Column("issue_id", sa.Uuid(), nullable=False),
        sa.Column("user_id", sa.UUID(), nullable=False),
        sa.Column("log_date", sa.Date(), nullable=False),
        sa.Column("hours", sa.Numeric(precision=5, scale=2), nullable=False),
        sa.Column("is_billable", sa.Boolean(), server_default=sa.text("true"), nullable=False),
        sa.Column("note", sa.Text(), server_default=sa.text("''"), nullable=False),
        sa.Column("approval", sa.Text(), server_default=sa.text("'pending'"), nullable=False),
        sa.Column("decided_by", sa.UUID(), nullable=True),
        sa.Column("decided_at", sa.DateTime(timezone=True), nullable=True),
        sa.Column(
            "created_at",
            sa.DateTime(timezone=True),
            server_default=sa.text("now()"),
            nullable=False,
        ),
        sa.Column(
            "updated_at",
            sa.DateTime(timezone=True),
            server_default=sa.text("now()"),
            nullable=False,
        ),
        sa.CheckConstraint(
            "approval IN ('pending', 'approved', 'rejected')", name=op.f("ck_time_logs_approval")
        ),
        sa.CheckConstraint("hours > 0 AND hours <= 24", name=op.f("ck_time_logs_hours")),
        sa.ForeignKeyConstraint(
            ["decided_by"], ["users.id"], name=op.f("fk_time_logs_decided_by_users")
        ),
        sa.ForeignKeyConstraint(
            ["project_id", "issue_id"],
            ["issues.project_id", "issues.id"],
            name=op.f("fk_time_logs_project_id_issue_id_issues"),
        ),
        sa.ForeignKeyConstraint(
            ["project_id"], ["projects.id"], name=op.f("fk_time_logs_project_id_projects")
        ),
        sa.ForeignKeyConstraint(["user_id"], ["users.id"], name=op.f("fk_time_logs_user_id_users")),
        sa.PrimaryKeyConstraint("id", name=op.f("pk_time_logs")),
        sa.UniqueConstraint("project_id", "id", name=op.f("uq_time_logs_project_id_id")),
    )
    op.create_index(op.f("ix_time_logs_issue_id"), "time_logs", ["issue_id"], unique=False)
    op.create_index(
        op.f("ix_time_logs_project_id_approval"),
        "time_logs",
        ["project_id", "approval"],
        unique=False,
    )
    op.create_index(
        op.f("ix_time_logs_user_id_log_date"), "time_logs", ["user_id", "log_date"], unique=False
    )
    op.add_column("issues", sa.Column("task_list_id", sa.Uuid(), nullable=True))
    op.add_column("issues", sa.Column("parent_task_id", sa.Uuid(), nullable=True))
    op.add_column("issues", sa.Column("start_date", sa.Date(), nullable=True))
    op.add_column(
        "issues", sa.Column("estimate_hours", sa.Numeric(precision=7, scale=2), nullable=True)
    )
    op.add_column(
        "issues",
        sa.Column(
            "custom_fields",
            postgresql.JSONB(astext_type=sa.Text()),
            server_default=sa.text("'{}'::jsonb"),
            nullable=False,
        ),
    )
    op.add_column(
        "issues", sa.Column("recurrence", postgresql.JSONB(astext_type=sa.Text()), nullable=True)
    )
    op.create_index(op.f("ix_issues_parent_task_id"), "issues", ["parent_task_id"], unique=False)
    op.create_index(op.f("ix_issues_task_list_id"), "issues", ["task_list_id"], unique=False)
    op.create_foreign_key(
        "fk_issues_project_id_parent_task_id_issues",
        "issues",
        "issues",
        ["project_id", "parent_task_id"],
        ["project_id", "id"],
    )
    op.create_foreign_key(
        op.f("fk_issues_project_id_task_list_id_task_lists"),
        "issues",
        "task_lists",
        ["project_id", "task_list_id"],
        ["project_id", "id"],
    )
    op.add_column("projects", sa.Column("owner_id", sa.UUID(), nullable=True))
    op.add_column("projects", sa.Column("group_id", sa.UUID(), nullable=True))
    op.add_column("projects", sa.Column("start_date", sa.Date(), nullable=True))
    op.add_column("projects", sa.Column("end_date", sa.Date(), nullable=True))
    op.add_column(
        "projects",
        sa.Column("is_strict", sa.Boolean(), server_default=sa.text("false"), nullable=False),
    )
    op.add_column(
        "projects",
        sa.Column(
            "modules",
            postgresql.JSONB(astext_type=sa.Text()),
            server_default=sa.text("'{}'::jsonb"),
            nullable=False,
        ),
    )
    op.add_column("projects", sa.Column("template_key", sa.Text(), nullable=True))
    op.create_index(op.f("ix_projects_group_id"), "projects", ["group_id"], unique=False)
    op.create_index(op.f("ix_projects_owner_id"), "projects", ["owner_id"], unique=False)
    op.create_foreign_key(
        op.f("fk_projects_group_id_project_groups"),
        "projects",
        "project_groups",
        ["group_id"],
        ["id"],
        ondelete="SET NULL",
    )
    op.create_foreign_key(
        op.f("fk_projects_owner_id_users"), "projects", "users", ["owner_id"], ["id"]
    )
    op.create_check_constraint(
        op.f("ck_issues_not_own_parent"), "issues", "parent_task_id IS NULL OR parent_task_id <> id"
    )
    op.create_check_constraint(
        op.f("ck_issues_estimate"),
        "issues",
        "estimate_hours IS NULL OR estimate_hours BETWEEN 0 AND 9999",
    )


def downgrade() -> None:
    raise NotImplementedError("Planwise rolls forward only (architecture.md 9.3)")
