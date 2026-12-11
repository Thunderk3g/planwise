-- Converted from Alembic revision 0002 (core_schema). Do not edit: migrations are append-only.

CREATE TABLE users (
    id UUID DEFAULT gen_random_uuid() NOT NULL, 
    email TEXT NOT NULL, 
    display_name TEXT NOT NULL, 
    password_hash TEXT NOT NULL, 
    is_admin BOOLEAN DEFAULT false NOT NULL, 
    is_active BOOLEAN DEFAULT true NOT NULL, 
    deactivated_at TIMESTAMP WITH TIME ZONE, 
    last_login_at TIMESTAMP WITH TIME ZONE, 
    password_changed_at TIMESTAMP WITH TIME ZONE, 
    created_at TIMESTAMP WITH TIME ZONE DEFAULT now() NOT NULL, 
    updated_at TIMESTAMP WITH TIME ZONE DEFAULT now() NOT NULL, 
    CONSTRAINT pk_users PRIMARY KEY (id)
);

CREATE UNIQUE INDEX uq_users_lower_email ON users (lower(email));

CREATE TABLE audit_events (
    id UUID DEFAULT gen_random_uuid() NOT NULL, 
    actor_id UUID, 
    action TEXT NOT NULL, 
    target_type TEXT, 
    target_id UUID, 
    ip INET, 
    details JSONB DEFAULT '{}'::jsonb NOT NULL, 
    created_at TIMESTAMP WITH TIME ZONE DEFAULT now() NOT NULL, 
    CONSTRAINT pk_audit_events PRIMARY KEY (id), 
    CONSTRAINT fk_audit_events_actor_id_users FOREIGN KEY(actor_id) REFERENCES users (id)
);

CREATE INDEX ix_audit_events_actor_id ON audit_events (actor_id);

CREATE INDEX ix_audit_events_created_at ON audit_events (created_at);

CREATE TABLE notification_prefs (
    user_id UUID NOT NULL, 
    email_mode TEXT DEFAULT 'immediate' NOT NULL, 
    mentions_immediately BOOLEAN DEFAULT true NOT NULL, 
    updated_at TIMESTAMP WITH TIME ZONE DEFAULT now() NOT NULL, 
    CONSTRAINT pk_notification_prefs PRIMARY KEY (user_id), 
    CONSTRAINT ck_notification_prefs_email_mode CHECK (email_mode IN ('off', 'immediate', 'daily')), 
    CONSTRAINT fk_notification_prefs_user_id_users FOREIGN KEY(user_id) REFERENCES users (id) ON DELETE CASCADE
);

CREATE TABLE password_resets (
    id UUID DEFAULT gen_random_uuid() NOT NULL, 
    user_id UUID NOT NULL, 
    token_hash BYTEA NOT NULL, 
    created_by UUID, 
    expires_at TIMESTAMP WITH TIME ZONE NOT NULL, 
    used_at TIMESTAMP WITH TIME ZONE, 
    created_at TIMESTAMP WITH TIME ZONE DEFAULT now() NOT NULL, 
    CONSTRAINT pk_password_resets PRIMARY KEY (id), 
    CONSTRAINT fk_password_resets_created_by_users FOREIGN KEY(created_by) REFERENCES users (id), 
    CONSTRAINT fk_password_resets_user_id_users FOREIGN KEY(user_id) REFERENCES users (id) ON DELETE CASCADE, 
    CONSTRAINT uq_password_resets_token_hash UNIQUE (token_hash)
);

CREATE INDEX ix_password_resets_created_by ON password_resets (created_by);

CREATE INDEX ix_password_resets_user_id ON password_resets (user_id);

CREATE TABLE projects (
    id UUID DEFAULT gen_random_uuid() NOT NULL, 
    key TEXT NOT NULL, 
    name TEXT NOT NULL, 
    description TEXT DEFAULT '' NOT NULL, 
    is_archived BOOLEAN DEFAULT false NOT NULL, 
    sprints_enabled BOOLEAN DEFAULT false NOT NULL, 
    story_points_enabled BOOLEAN DEFAULT false NOT NULL, 
    done_window_days INTEGER DEFAULT 14 NOT NULL, 
    next_issue_number INTEGER DEFAULT 1 NOT NULL, 
    created_by UUID, 
    created_at TIMESTAMP WITH TIME ZONE DEFAULT now() NOT NULL, 
    updated_at TIMESTAMP WITH TIME ZONE DEFAULT now() NOT NULL, 
    CONSTRAINT pk_projects PRIMARY KEY (id), 
    CONSTRAINT ck_projects_key_format CHECK (key ~ '^[A-Z][A-Z0-9]{1,9}$'), 
    CONSTRAINT ck_projects_done_window CHECK (done_window_days BETWEEN 1 AND 365), 
    CONSTRAINT fk_projects_created_by_users FOREIGN KEY(created_by) REFERENCES users (id), 
    CONSTRAINT uq_projects_key UNIQUE (key)
);

CREATE TABLE sessions (
    id UUID DEFAULT gen_random_uuid() NOT NULL, 
    user_id UUID NOT NULL, 
    token_hash BYTEA NOT NULL, 
    last_activity_at TIMESTAMP WITH TIME ZONE DEFAULT now() NOT NULL, 
    expires_at TIMESTAMP WITH TIME ZONE NOT NULL, 
    revoked_at TIMESTAMP WITH TIME ZONE, 
    revoke_reason TEXT, 
    ip INET, 
    user_agent TEXT, 
    created_at TIMESTAMP WITH TIME ZONE DEFAULT now() NOT NULL, 
    CONSTRAINT pk_sessions PRIMARY KEY (id), 
    CONSTRAINT fk_sessions_user_id_users FOREIGN KEY(user_id) REFERENCES users (id) ON DELETE CASCADE, 
    CONSTRAINT uq_sessions_token_hash UNIQUE (token_hash)
);

CREATE INDEX ix_sessions_user_id ON sessions (user_id);

CREATE TABLE user_activity_days (
    user_id UUID NOT NULL, 
    day DATE NOT NULL, 
    CONSTRAINT pk_user_activity_days PRIMARY KEY (user_id, day), 
    CONSTRAINT fk_user_activity_days_user_id_users FOREIGN KEY(user_id) REFERENCES users (id) ON DELETE CASCADE
);

CREATE TABLE invites (
    id UUID DEFAULT gen_random_uuid() NOT NULL, 
    email TEXT NOT NULL, 
    token_hash BYTEA NOT NULL, 
    invited_by UUID, 
    make_admin BOOLEAN DEFAULT false NOT NULL, 
    project_id UUID, 
    project_role TEXT, 
    expires_at TIMESTAMP WITH TIME ZONE NOT NULL, 
    accepted_at TIMESTAMP WITH TIME ZONE, 
    accepted_user_id UUID, 
    revoked_at TIMESTAMP WITH TIME ZONE, 
    created_at TIMESTAMP WITH TIME ZONE DEFAULT now() NOT NULL, 
    CONSTRAINT pk_invites PRIMARY KEY (id), 
    CONSTRAINT ck_invites_project_role CHECK (project_role IS NULL OR project_role IN ('viewer', 'member', 'admin')), 
    CONSTRAINT ck_invites_project_pair CHECK ((project_id IS NULL) = (project_role IS NULL)), 
    CONSTRAINT fk_invites_accepted_user_id_users FOREIGN KEY(accepted_user_id) REFERENCES users (id), 
    CONSTRAINT fk_invites_invited_by_users FOREIGN KEY(invited_by) REFERENCES users (id), 
    CONSTRAINT fk_invites_project_id_projects FOREIGN KEY(project_id) REFERENCES projects (id), 
    CONSTRAINT uq_invites_token_hash UNIQUE (token_hash)
);

CREATE INDEX ix_invites_accepted_user_id ON invites (accepted_user_id);

CREATE INDEX ix_invites_invited_by ON invites (invited_by);

CREATE INDEX ix_invites_lower_email ON invites (lower(email));

CREATE INDEX ix_invites_project_id ON invites (project_id);

CREATE TABLE labels (
    id UUID DEFAULT gen_random_uuid() NOT NULL, 
    project_id UUID NOT NULL, 
    name TEXT NOT NULL, 
    color TEXT DEFAULT 'gray' NOT NULL, 
    created_at TIMESTAMP WITH TIME ZONE DEFAULT now() NOT NULL, 
    CONSTRAINT pk_labels PRIMARY KEY (id), 
    CONSTRAINT fk_labels_project_id_projects FOREIGN KEY(project_id) REFERENCES projects (id), 
    CONSTRAINT uq_labels_project_id_id UNIQUE (project_id, id)
);

CREATE UNIQUE INDEX uq_labels_project_id_lower_name ON labels (project_id, lower(name));

CREATE TABLE project_members (
    project_id UUID NOT NULL, 
    user_id UUID NOT NULL, 
    role TEXT NOT NULL, 
    created_at TIMESTAMP WITH TIME ZONE DEFAULT now() NOT NULL, 
    CONSTRAINT pk_project_members PRIMARY KEY (project_id, user_id), 
    CONSTRAINT ck_project_members_role CHECK (role IN ('viewer', 'member', 'admin')), 
    CONSTRAINT fk_project_members_project_id_projects FOREIGN KEY(project_id) REFERENCES projects (id), 
    CONSTRAINT fk_project_members_user_id_users FOREIGN KEY(user_id) REFERENCES users (id) ON DELETE CASCADE
);

CREATE INDEX ix_project_members_user_id ON project_members (user_id);

CREATE TABLE saved_filters (
    id UUID DEFAULT gen_random_uuid() NOT NULL, 
    owner_id UUID NOT NULL, 
    project_id UUID, 
    name TEXT NOT NULL, 
    query JSONB NOT NULL, 
    schema_version SMALLINT DEFAULT 1 NOT NULL, 
    created_at TIMESTAMP WITH TIME ZONE DEFAULT now() NOT NULL, 
    updated_at TIMESTAMP WITH TIME ZONE DEFAULT now() NOT NULL, 
    CONSTRAINT pk_saved_filters PRIMARY KEY (id), 
    CONSTRAINT fk_saved_filters_owner_id_users FOREIGN KEY(owner_id) REFERENCES users (id) ON DELETE CASCADE, 
    CONSTRAINT fk_saved_filters_project_id_projects FOREIGN KEY(project_id) REFERENCES projects (id)
);

CREATE INDEX ix_saved_filters_project_id ON saved_filters (project_id);

CREATE UNIQUE INDEX uq_saved_filters_owner_lower_name ON saved_filters (owner_id, lower(name));

CREATE TABLE sprints (
    id UUID DEFAULT gen_random_uuid() NOT NULL, 
    project_id UUID NOT NULL, 
    name TEXT NOT NULL, 
    goal TEXT DEFAULT '' NOT NULL, 
    state TEXT DEFAULT 'planned' NOT NULL, 
    start_date DATE, 
    end_date DATE, 
    started_at TIMESTAMP WITH TIME ZONE, 
    completed_at TIMESTAMP WITH TIME ZONE, 
    created_at TIMESTAMP WITH TIME ZONE DEFAULT now() NOT NULL, 
    updated_at TIMESTAMP WITH TIME ZONE DEFAULT now() NOT NULL, 
    CONSTRAINT pk_sprints PRIMARY KEY (id), 
    CONSTRAINT ck_sprints_completed CHECK ((state = 'completed') = (completed_at IS NOT NULL)), 
    CONSTRAINT ck_sprints_state CHECK (state IN ('planned', 'active', 'completed')), 
    CONSTRAINT fk_sprints_project_id_projects FOREIGN KEY(project_id) REFERENCES projects (id), 
    CONSTRAINT uq_sprints_project_id_id UNIQUE (project_id, id)
);

CREATE UNIQUE INDEX uq_sprints_one_active ON sprints (project_id) WHERE state = 'active';

CREATE TABLE statuses (
    id UUID DEFAULT gen_random_uuid() NOT NULL, 
    project_id UUID NOT NULL, 
    name TEXT NOT NULL, 
    category TEXT NOT NULL, 
    position INTEGER NOT NULL, 
    created_at TIMESTAMP WITH TIME ZONE DEFAULT now() NOT NULL, 
    updated_at TIMESTAMP WITH TIME ZONE DEFAULT now() NOT NULL, 
    CONSTRAINT pk_statuses PRIMARY KEY (id), 
    CONSTRAINT ck_statuses_category CHECK (category IN ('todo', 'in_progress', 'done')), 
    CONSTRAINT fk_statuses_project_id_projects FOREIGN KEY(project_id) REFERENCES projects (id), 
    CONSTRAINT uq_statuses_project_id_id UNIQUE (project_id, id)
);

CREATE UNIQUE INDEX uq_statuses_project_id_lower_name ON statuses (project_id, lower(name));

CREATE TABLE issues (
    id UUID DEFAULT gen_random_uuid() NOT NULL, 
    project_id UUID NOT NULL, 
    number INTEGER NOT NULL, 
    type TEXT DEFAULT 'task' NOT NULL, 
    template_key TEXT, 
    title TEXT NOT NULL, 
    description_md TEXT DEFAULT '' NOT NULL, 
    search_body TEXT DEFAULT '' NOT NULL, 
    status_id UUID NOT NULL, 
    priority SMALLINT DEFAULT 3 NOT NULL, 
    assignee_id UUID, 
    reporter_id UUID NOT NULL, 
    due_date DATE, 
    story_points SMALLINT, 
    parent_id UUID, 
    sprint_id UUID, 
    rank TEXT COLLATE "C" NOT NULL, 
    search_vector TSVECTOR GENERATED ALWAYS AS (setweight(to_tsvector('simple'::regconfig, translate(title, E'\u200c\u200d', '')), 'A') || setweight(to_tsvector('simple'::regconfig, search_body), 'B') || setweight(to_tsvector('english'::regconfig, translate(title, E'\u200c\u200d', '')), 'A') || setweight(to_tsvector('english'::regconfig, search_body), 'B')) STORED NOT NULL, 
    resolved_at TIMESTAMP WITH TIME ZONE, 
    deleted_at TIMESTAMP WITH TIME ZONE, 
    deleted_by UUID, 
    created_at TIMESTAMP WITH TIME ZONE DEFAULT now() NOT NULL, 
    updated_at TIMESTAMP WITH TIME ZONE DEFAULT now() NOT NULL, 
    CONSTRAINT pk_issues PRIMARY KEY (id), 
    CONSTRAINT ck_issues_epic_no_parent CHECK (NOT (type = 'epic' AND parent_id IS NOT NULL)), 
    CONSTRAINT ck_issues_type CHECK (type IN ('task', 'bug', 'story', 'epic')), 
    CONSTRAINT ck_issues_priority CHECK (priority BETWEEN 1 AND 5), 
    CONSTRAINT ck_issues_points CHECK (story_points IS NULL OR story_points BETWEEN 0 AND 999), 
    CONSTRAINT fk_issues_assignee_id_users FOREIGN KEY(assignee_id) REFERENCES users (id), 
    CONSTRAINT fk_issues_deleted_by_users FOREIGN KEY(deleted_by) REFERENCES users (id), 
    CONSTRAINT fk_issues_project_id_parent_id_issues FOREIGN KEY(project_id, parent_id) REFERENCES issues (project_id, id), 
    CONSTRAINT fk_issues_project_id_sprint_id_sprints FOREIGN KEY(project_id, sprint_id) REFERENCES sprints (project_id, id), 
    CONSTRAINT fk_issues_project_id_status_id_statuses FOREIGN KEY(project_id, status_id) REFERENCES statuses (project_id, id), 
    CONSTRAINT fk_issues_project_id_projects FOREIGN KEY(project_id) REFERENCES projects (id), 
    CONSTRAINT fk_issues_reporter_id_users FOREIGN KEY(reporter_id) REFERENCES users (id), 
    CONSTRAINT uq_issues_project_id_id UNIQUE (project_id, id), 
    CONSTRAINT uq_issues_project_id_number UNIQUE (project_id, number), 
    CONSTRAINT uq_issues_project_id_rank UNIQUE (project_id, rank) DEFERRABLE INITIALLY IMMEDIATE
);

CREATE INDEX ix_issues_assignee_id ON issues (assignee_id) WHERE deleted_at IS NULL;

CREATE INDEX ix_issues_search_body_trgm ON issues USING gin (search_body gin_trgm_ops);

CREATE INDEX ix_issues_due_date ON issues (due_date) WHERE deleted_at IS NULL;

CREATE INDEX ix_issues_parent_id ON issues (parent_id);

CREATE INDEX ix_issues_project_id_status_id_rank ON issues (project_id, status_id, rank);

CREATE INDEX ix_issues_reporter_id ON issues (reporter_id);

CREATE INDEX ix_issues_search_vector ON issues USING gin (search_vector);

CREATE INDEX ix_issues_sprint_id ON issues (sprint_id);

CREATE INDEX ix_issues_title_trgm ON issues USING gin (title gin_trgm_ops);

CREATE TABLE comments (
    id UUID DEFAULT gen_random_uuid() NOT NULL, 
    issue_id UUID NOT NULL, 
    author_id UUID NOT NULL, 
    body_md TEXT NOT NULL, 
    edited_at TIMESTAMP WITH TIME ZONE, 
    deleted_at TIMESTAMP WITH TIME ZONE, 
    deleted_by UUID, 
    created_at TIMESTAMP WITH TIME ZONE DEFAULT now() NOT NULL, 
    updated_at TIMESTAMP WITH TIME ZONE DEFAULT now() NOT NULL, 
    CONSTRAINT pk_comments PRIMARY KEY (id), 
    CONSTRAINT fk_comments_author_id_users FOREIGN KEY(author_id) REFERENCES users (id), 
    CONSTRAINT fk_comments_deleted_by_users FOREIGN KEY(deleted_by) REFERENCES users (id), 
    CONSTRAINT fk_comments_issue_id_issues FOREIGN KEY(issue_id) REFERENCES issues (id), 
    CONSTRAINT uq_comments_issue_id_id UNIQUE (issue_id, id)
);

CREATE INDEX ix_comments_author_id ON comments (author_id);

CREATE INDEX ix_comments_issue_id_created_at ON comments (issue_id, created_at);

CREATE TABLE issue_events (
    id UUID DEFAULT gen_random_uuid() NOT NULL, 
    project_id UUID NOT NULL, 
    issue_id UUID NOT NULL, 
    actor_id UUID, 
    kind TEXT NOT NULL, 
    field TEXT, 
    old_value JSONB, 
    new_value JSONB, 
    schema_version SMALLINT DEFAULT 1 NOT NULL, 
    created_at TIMESTAMP WITH TIME ZONE DEFAULT now() NOT NULL, 
    CONSTRAINT pk_issue_events PRIMARY KEY (id), 
    CONSTRAINT ck_issue_events_kind CHECK (kind IN ('created', 'field_changed', 'deleted', 'restored', 'comment_added', 'comment_edited', 'comment_deleted', 'attachment_added', 'attachment_removed', 'sprint_carried_over')), 
    CONSTRAINT fk_issue_events_actor_id_users FOREIGN KEY(actor_id) REFERENCES users (id), 
    CONSTRAINT fk_issue_events_issue_id_issues FOREIGN KEY(issue_id) REFERENCES issues (id), 
    CONSTRAINT fk_issue_events_project_id_projects FOREIGN KEY(project_id) REFERENCES projects (id)
);

CREATE INDEX ix_issue_events_actor_id ON issue_events (actor_id);

CREATE INDEX ix_issue_events_issue_id_created_at ON issue_events (issue_id, created_at);

CREATE INDEX ix_issue_events_project_id ON issue_events (project_id);

CREATE TABLE issue_labels (
    project_id UUID NOT NULL, 
    issue_id UUID NOT NULL, 
    label_id UUID NOT NULL, 
    CONSTRAINT pk_issue_labels PRIMARY KEY (issue_id, label_id), 
    CONSTRAINT fk_issue_labels_project_id_issue_id_issues FOREIGN KEY(project_id, issue_id) REFERENCES issues (project_id, id), 
    CONSTRAINT fk_issue_labels_project_id_label_id_labels FOREIGN KEY(project_id, label_id) REFERENCES labels (project_id, id) ON DELETE CASCADE
);

CREATE INDEX ix_issue_labels_label_id ON issue_labels (label_id);

CREATE INDEX ix_issue_labels_project_id_issue_id ON issue_labels (project_id, issue_id);

CREATE INDEX ix_issue_labels_project_id_label_id ON issue_labels (project_id, label_id);

CREATE TABLE notifications (
    id UUID DEFAULT gen_random_uuid() NOT NULL, 
    user_id UUID NOT NULL, 
    project_id UUID, 
    issue_id UUID, 
    actor_id UUID, 
    kind TEXT NOT NULL, 
    payload JSONB DEFAULT '{}'::jsonb NOT NULL, 
    schema_version SMALLINT DEFAULT 1 NOT NULL, 
    read_at TIMESTAMP WITH TIME ZONE, 
    email_state TEXT DEFAULT 'skipped' NOT NULL, 
    email_attempts SMALLINT DEFAULT 0 NOT NULL, 
    next_attempt_at TIMESTAMP WITH TIME ZONE, 
    last_error TEXT, 
    sent_at TIMESTAMP WITH TIME ZONE, 
    dedupe_key TEXT, 
    created_at TIMESTAMP WITH TIME ZONE DEFAULT now() NOT NULL, 
    CONSTRAINT pk_notifications PRIMARY KEY (id), 
    CONSTRAINT ck_notifications_email_state CHECK (email_state IN ('skipped', 'pending', 'digest', 'sent', 'failed')), 
    CONSTRAINT fk_notifications_actor_id_users FOREIGN KEY(actor_id) REFERENCES users (id), 
    CONSTRAINT fk_notifications_issue_id_issues FOREIGN KEY(issue_id) REFERENCES issues (id), 
    CONSTRAINT fk_notifications_project_id_projects FOREIGN KEY(project_id) REFERENCES projects (id), 
    CONSTRAINT fk_notifications_user_id_users FOREIGN KEY(user_id) REFERENCES users (id) ON DELETE CASCADE
);

CREATE INDEX ix_notifications_actor_id ON notifications (actor_id);

CREATE INDEX ix_notifications_email_due ON notifications (next_attempt_at) WHERE email_state IN ('pending', 'digest');

CREATE INDEX ix_notifications_issue_id ON notifications (issue_id);

CREATE INDEX ix_notifications_project_id ON notifications (project_id);

CREATE INDEX ix_notifications_user_id_read_at_created_at ON notifications (user_id, read_at, created_at);

CREATE UNIQUE INDEX uq_notifications_dedupe_key ON notifications (dedupe_key) WHERE dedupe_key IS NOT NULL;

CREATE TABLE attachments (
    id UUID DEFAULT gen_random_uuid() NOT NULL, 
    project_id UUID NOT NULL, 
    issue_id UUID, 
    comment_id UUID, 
    state TEXT DEFAULT 'staged' NOT NULL, 
    uploaded_by UUID NOT NULL, 
    filename TEXT NOT NULL, 
    storage_key TEXT NOT NULL, 
    mime_type TEXT NOT NULL, 
    size_bytes BIGINT NOT NULL, 
    sha256 TEXT NOT NULL, 
    deleted_at TIMESTAMP WITH TIME ZONE, 
    deleted_by UUID, 
    created_at TIMESTAMP WITH TIME ZONE DEFAULT now() NOT NULL, 
    CONSTRAINT pk_attachments PRIMARY KEY (id), 
    CONSTRAINT ck_attachments_attached_has_issue CHECK (state = 'staged' OR issue_id IS NOT NULL), 
    CONSTRAINT ck_attachments_state CHECK (state IN ('staged', 'attached', 'deleted')), 
    CONSTRAINT fk_attachments_deleted_by_users FOREIGN KEY(deleted_by) REFERENCES users (id), 
    CONSTRAINT fk_attachments_issue_id_comment_id_comments FOREIGN KEY(issue_id, comment_id) REFERENCES comments (issue_id, id), 
    CONSTRAINT fk_attachments_project_id_issue_id_issues FOREIGN KEY(project_id, issue_id) REFERENCES issues (project_id, id), 
    CONSTRAINT fk_attachments_project_id_projects FOREIGN KEY(project_id) REFERENCES projects (id), 
    CONSTRAINT fk_attachments_uploaded_by_users FOREIGN KEY(uploaded_by) REFERENCES users (id)
);

CREATE INDEX ix_attachments_comment_id ON attachments (comment_id);

CREATE INDEX ix_attachments_created_at ON attachments (created_at) WHERE state = 'staged';

CREATE INDEX ix_attachments_issue_id ON attachments (issue_id);

CREATE INDEX ix_attachments_project_id ON attachments (project_id);

CREATE INDEX ix_attachments_uploaded_by_created_at ON attachments (uploaded_by, created_at);

REVOKE UPDATE, DELETE, TRUNCATE ON issue_events, audit_events FROM planwise_app;
