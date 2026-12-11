-- Converted from Alembic revision 0003 (demo_features). Do not edit: migrations are append-only.

CREATE TABLE project_groups (
    id UUID DEFAULT gen_random_uuid() NOT NULL, 
    name TEXT NOT NULL, 
    created_at TIMESTAMP WITH TIME ZONE DEFAULT now() NOT NULL, 
    CONSTRAINT pk_project_groups PRIMARY KEY (id)
);

CREATE UNIQUE INDEX uq_project_groups_lower_name ON project_groups (lower(name));

CREATE TABLE teams (
    id UUID DEFAULT gen_random_uuid() NOT NULL, 
    name TEXT NOT NULL, 
    description TEXT DEFAULT '' NOT NULL, 
    created_at TIMESTAMP WITH TIME ZONE DEFAULT now() NOT NULL, 
    CONSTRAINT pk_teams PRIMARY KEY (id)
);

CREATE UNIQUE INDEX uq_teams_lower_name ON teams (lower(name));

CREATE TABLE team_members (
    team_id UUID NOT NULL, 
    user_id UUID NOT NULL, 
    CONSTRAINT pk_team_members PRIMARY KEY (team_id, user_id), 
    CONSTRAINT fk_team_members_team_id_teams FOREIGN KEY(team_id) REFERENCES teams (id) ON DELETE CASCADE, 
    CONSTRAINT fk_team_members_user_id_users FOREIGN KEY(user_id) REFERENCES users (id) ON DELETE CASCADE
);

CREATE INDEX ix_team_members_user_id ON team_members (user_id);

CREATE TABLE custom_fields (
    id UUID DEFAULT gen_random_uuid() NOT NULL, 
    project_id UUID NOT NULL, 
    name TEXT NOT NULL, 
    kind TEXT DEFAULT 'text' NOT NULL, 
    options JSONB DEFAULT '[]'::jsonb NOT NULL, 
    position INTEGER DEFAULT 0 NOT NULL, 
    created_at TIMESTAMP WITH TIME ZONE DEFAULT now() NOT NULL, 
    CONSTRAINT pk_custom_fields PRIMARY KEY (id), 
    CONSTRAINT ck_custom_fields_kind CHECK (kind IN ('text', 'number', 'date', 'select')), 
    CONSTRAINT fk_custom_fields_project_id_projects FOREIGN KEY(project_id) REFERENCES projects (id), 
    CONSTRAINT uq_custom_fields_project_id_id UNIQUE (project_id, id)
);

CREATE UNIQUE INDEX uq_custom_fields_project_id_lower_name ON custom_fields (project_id, lower(name));

CREATE TABLE pages (
    id UUID DEFAULT gen_random_uuid() NOT NULL, 
    project_id UUID NOT NULL, 
    title TEXT NOT NULL, 
    body_md TEXT DEFAULT '' NOT NULL, 
    created_by UUID, 
    updated_by UUID, 
    created_at TIMESTAMP WITH TIME ZONE DEFAULT now() NOT NULL, 
    updated_at TIMESTAMP WITH TIME ZONE DEFAULT now() NOT NULL, 
    CONSTRAINT pk_pages PRIMARY KEY (id), 
    CONSTRAINT fk_pages_created_by_users FOREIGN KEY(created_by) REFERENCES users (id), 
    CONSTRAINT fk_pages_project_id_projects FOREIGN KEY(project_id) REFERENCES projects (id), 
    CONSTRAINT fk_pages_updated_by_users FOREIGN KEY(updated_by) REFERENCES users (id), 
    CONSTRAINT uq_pages_project_id_id UNIQUE (project_id, id)
);

CREATE INDEX ix_pages_project_id ON pages (project_id);

CREATE TABLE phases (
    id UUID DEFAULT gen_random_uuid() NOT NULL, 
    project_id UUID NOT NULL, 
    name TEXT NOT NULL, 
    owner_id UUID, 
    start_date DATE, 
    end_date DATE, 
    position INTEGER DEFAULT 0 NOT NULL, 
    created_at TIMESTAMP WITH TIME ZONE DEFAULT now() NOT NULL, 
    updated_at TIMESTAMP WITH TIME ZONE DEFAULT now() NOT NULL, 
    CONSTRAINT pk_phases PRIMARY KEY (id), 
    CONSTRAINT fk_phases_owner_id_users FOREIGN KEY(owner_id) REFERENCES users (id), 
    CONSTRAINT fk_phases_project_id_projects FOREIGN KEY(project_id) REFERENCES projects (id), 
    CONSTRAINT uq_phases_project_id_id UNIQUE (project_id, id)
);

CREATE INDEX ix_phases_project_id ON phases (project_id);

CREATE TABLE workflow_rules (
    id UUID DEFAULT gen_random_uuid() NOT NULL, 
    project_id UUID NOT NULL, 
    name TEXT NOT NULL, 
    trigger TEXT NOT NULL, 
    to_status_id UUID, 
    action TEXT NOT NULL, 
    action_user_id UUID, 
    action_priority SMALLINT, 
    is_active BOOLEAN DEFAULT true NOT NULL, 
    created_by UUID, 
    created_at TIMESTAMP WITH TIME ZONE DEFAULT now() NOT NULL, 
    updated_at TIMESTAMP WITH TIME ZONE DEFAULT now() NOT NULL, 
    CONSTRAINT pk_workflow_rules PRIMARY KEY (id), 
    CONSTRAINT ck_workflow_rules_action CHECK (action IN ('notify_user', 'assign_user', 'set_priority')), 
    CONSTRAINT ck_workflow_rules_trigger CHECK (trigger IN ('created', 'status_changed')), 
    CONSTRAINT fk_workflow_rules_action_user_id_users FOREIGN KEY(action_user_id) REFERENCES users (id), 
    CONSTRAINT fk_workflow_rules_created_by_users FOREIGN KEY(created_by) REFERENCES users (id), 
    CONSTRAINT fk_workflow_rules_project_id_projects FOREIGN KEY(project_id) REFERENCES projects (id), 
    CONSTRAINT uq_workflow_rules_project_id_id UNIQUE (project_id, id)
);

CREATE INDEX ix_workflow_rules_project_id ON workflow_rules (project_id);

CREATE TABLE task_lists (
    id UUID DEFAULT gen_random_uuid() NOT NULL, 
    project_id UUID NOT NULL, 
    phase_id UUID, 
    name TEXT NOT NULL, 
    position INTEGER DEFAULT 0 NOT NULL, 
    created_at TIMESTAMP WITH TIME ZONE DEFAULT now() NOT NULL, 
    updated_at TIMESTAMP WITH TIME ZONE DEFAULT now() NOT NULL, 
    CONSTRAINT pk_task_lists PRIMARY KEY (id), 
    CONSTRAINT fk_task_lists_project_id_phase_id_phases FOREIGN KEY(project_id, phase_id) REFERENCES phases (project_id, id), 
    CONSTRAINT fk_task_lists_project_id_projects FOREIGN KEY(project_id) REFERENCES projects (id), 
    CONSTRAINT uq_task_lists_project_id_id UNIQUE (project_id, id)
);

CREATE INDEX ix_task_lists_phase_id ON task_lists (phase_id);

CREATE INDEX ix_task_lists_project_id ON task_lists (project_id);

CREATE TABLE issue_dependencies (
    project_id UUID NOT NULL, 
    predecessor_id UUID NOT NULL, 
    successor_id UUID NOT NULL, 
    created_at TIMESTAMP WITH TIME ZONE DEFAULT now() NOT NULL, 
    CONSTRAINT pk_issue_dependencies PRIMARY KEY (predecessor_id, successor_id), 
    CONSTRAINT ck_issue_dependencies_not_self CHECK (predecessor_id <> successor_id), 
    CONSTRAINT fk_issue_dependencies_predecessor_issues FOREIGN KEY(project_id, predecessor_id) REFERENCES issues (project_id, id), 
    CONSTRAINT fk_issue_dependencies_successor_issues FOREIGN KEY(project_id, successor_id) REFERENCES issues (project_id, id)
);

CREATE INDEX ix_issue_dependencies_project_id ON issue_dependencies (project_id);

CREATE INDEX ix_issue_dependencies_successor_id ON issue_dependencies (successor_id);

CREATE TABLE issue_followers (
    project_id UUID NOT NULL, 
    issue_id UUID NOT NULL, 
    user_id UUID NOT NULL, 
    created_at TIMESTAMP WITH TIME ZONE DEFAULT now() NOT NULL, 
    CONSTRAINT pk_issue_followers PRIMARY KEY (issue_id, user_id), 
    CONSTRAINT fk_issue_followers_project_id_issue_id_issues FOREIGN KEY(project_id, issue_id) REFERENCES issues (project_id, id), 
    CONSTRAINT fk_issue_followers_user_id_users FOREIGN KEY(user_id) REFERENCES users (id) ON DELETE CASCADE
);

CREATE INDEX ix_issue_followers_user_id ON issue_followers (user_id);

CREATE TABLE time_logs (
    id UUID DEFAULT gen_random_uuid() NOT NULL, 
    project_id UUID NOT NULL, 
    issue_id UUID NOT NULL, 
    user_id UUID NOT NULL, 
    log_date DATE NOT NULL, 
    hours NUMERIC(5, 2) NOT NULL, 
    is_billable BOOLEAN DEFAULT true NOT NULL, 
    note TEXT DEFAULT '' NOT NULL, 
    approval TEXT DEFAULT 'pending' NOT NULL, 
    decided_by UUID, 
    decided_at TIMESTAMP WITH TIME ZONE, 
    created_at TIMESTAMP WITH TIME ZONE DEFAULT now() NOT NULL, 
    updated_at TIMESTAMP WITH TIME ZONE DEFAULT now() NOT NULL, 
    CONSTRAINT pk_time_logs PRIMARY KEY (id), 
    CONSTRAINT ck_time_logs_approval CHECK (approval IN ('pending', 'approved', 'rejected')), 
    CONSTRAINT ck_time_logs_hours CHECK (hours > 0 AND hours <= 24), 
    CONSTRAINT fk_time_logs_decided_by_users FOREIGN KEY(decided_by) REFERENCES users (id), 
    CONSTRAINT fk_time_logs_project_id_issue_id_issues FOREIGN KEY(project_id, issue_id) REFERENCES issues (project_id, id), 
    CONSTRAINT fk_time_logs_project_id_projects FOREIGN KEY(project_id) REFERENCES projects (id), 
    CONSTRAINT fk_time_logs_user_id_users FOREIGN KEY(user_id) REFERENCES users (id), 
    CONSTRAINT uq_time_logs_project_id_id UNIQUE (project_id, id)
);

CREATE INDEX ix_time_logs_issue_id ON time_logs (issue_id);

CREATE INDEX ix_time_logs_project_id_approval ON time_logs (project_id, approval);

CREATE INDEX ix_time_logs_user_id_log_date ON time_logs (user_id, log_date);

ALTER TABLE issues ADD COLUMN task_list_id UUID;

ALTER TABLE issues ADD COLUMN parent_task_id UUID;

ALTER TABLE issues ADD COLUMN start_date DATE;

ALTER TABLE issues ADD COLUMN estimate_hours NUMERIC(7, 2);

ALTER TABLE issues ADD COLUMN custom_fields JSONB DEFAULT '{}'::jsonb NOT NULL;

ALTER TABLE issues ADD COLUMN recurrence JSONB;

CREATE INDEX ix_issues_parent_task_id ON issues (parent_task_id);

CREATE INDEX ix_issues_task_list_id ON issues (task_list_id);

ALTER TABLE issues ADD CONSTRAINT fk_issues_project_id_parent_task_id_issues FOREIGN KEY(project_id, parent_task_id) REFERENCES issues (project_id, id);

ALTER TABLE issues ADD CONSTRAINT fk_issues_project_id_task_list_id_task_lists FOREIGN KEY(project_id, task_list_id) REFERENCES task_lists (project_id, id);

ALTER TABLE projects ADD COLUMN owner_id UUID;

ALTER TABLE projects ADD COLUMN group_id UUID;

ALTER TABLE projects ADD COLUMN start_date DATE;

ALTER TABLE projects ADD COLUMN end_date DATE;

ALTER TABLE projects ADD COLUMN is_strict BOOLEAN DEFAULT false NOT NULL;

ALTER TABLE projects ADD COLUMN modules JSONB DEFAULT '{}'::jsonb NOT NULL;

ALTER TABLE projects ADD COLUMN template_key TEXT;

CREATE INDEX ix_projects_group_id ON projects (group_id);

CREATE INDEX ix_projects_owner_id ON projects (owner_id);

ALTER TABLE projects ADD CONSTRAINT fk_projects_group_id_project_groups FOREIGN KEY(group_id) REFERENCES project_groups (id) ON DELETE SET NULL;

ALTER TABLE projects ADD CONSTRAINT fk_projects_owner_id_users FOREIGN KEY(owner_id) REFERENCES users (id);

ALTER TABLE issues ADD CONSTRAINT ck_issues_not_own_parent CHECK (parent_task_id IS NULL OR parent_task_id <> id);

ALTER TABLE issues ADD CONSTRAINT ck_issues_estimate CHECK (estimate_hours IS NULL OR estimate_hours BETWEEN 0 AND 9999);
