-- Converted from Alembic revision 0004 (meetings_and_ai). Do not edit: migrations are append-only.

CREATE TABLE ai_usage (
    id UUID DEFAULT gen_random_uuid() NOT NULL, 
    kind TEXT NOT NULL, 
    purpose TEXT NOT NULL, 
    user_id UUID, 
    meeting_id UUID, 
    provider TEXT NOT NULL, 
    model TEXT NOT NULL, 
    audio_seconds INTEGER DEFAULT 0 NOT NULL, 
    input_tokens INTEGER DEFAULT 0 NOT NULL, 
    output_tokens INTEGER DEFAULT 0 NOT NULL, 
    created_at TIMESTAMP WITH TIME ZONE DEFAULT now() NOT NULL, 
    CONSTRAINT pk_ai_usage PRIMARY KEY (id), 
    CONSTRAINT ck_ai_usage_kind CHECK (kind IN ('speech', 'ai')), 
    CONSTRAINT fk_ai_usage_user_id_users FOREIGN KEY(user_id) REFERENCES users (id) ON DELETE SET NULL
);

CREATE INDEX ix_ai_usage_created_at ON ai_usage (created_at);

CREATE INDEX ix_ai_usage_user_id ON ai_usage (user_id);

CREATE TABLE integration_settings (
    kind TEXT NOT NULL, 
    provider TEXT DEFAULT '' NOT NULL, 
    model TEXT DEFAULT '' NOT NULL, 
    secret BYTEA, 
    secret_hint TEXT DEFAULT '' NOT NULL, 
    options JSONB DEFAULT '{}'::jsonb NOT NULL, 
    updated_by UUID, 
    updated_at TIMESTAMP WITH TIME ZONE DEFAULT now() NOT NULL, 
    CONSTRAINT pk_integration_settings PRIMARY KEY (kind), 
    CONSTRAINT ck_integration_settings_kind CHECK (kind IN ('speech', 'ai', 'meetings')), 
    CONSTRAINT fk_integration_settings_updated_by_users FOREIGN KEY(updated_by) REFERENCES users (id) ON DELETE SET NULL
);

CREATE INDEX ix_integration_settings_updated_by ON integration_settings (updated_by);

CREATE TABLE meetings (
    id UUID DEFAULT gen_random_uuid() NOT NULL, 
    project_id UUID NOT NULL, 
    created_by UUID, 
    title TEXT NOT NULL, 
    held_on DATE NOT NULL, 
    language TEXT DEFAULT 'unknown' NOT NULL, 
    minutes_language TEXT DEFAULT 'en' NOT NULL, 
    source TEXT NOT NULL, 
    filename TEXT DEFAULT '' NOT NULL, 
    status TEXT DEFAULT 'uploading' NOT NULL, 
    stage TEXT DEFAULT '' NOT NULL, 
    error_code TEXT, 
    error TEXT, 
    next_seq INTEGER DEFAULT 0 NOT NULL, 
    size_bytes BIGINT DEFAULT 0 NOT NULL, 
    duration_seconds INTEGER DEFAULT 0 NOT NULL, 
    pieces_total INTEGER DEFAULT 0 NOT NULL, 
    pieces_done INTEGER DEFAULT 0 NOT NULL, 
    consent_at TIMESTAMP WITH TIME ZONE NOT NULL, 
    summary TEXT DEFAULT '' NOT NULL, 
    minutes_md TEXT DEFAULT '' NOT NULL, 
    decisions JSONB DEFAULT '[]'::jsonb NOT NULL, 
    transcript TEXT DEFAULT '' NOT NULL, 
    clean_parts JSONB DEFAULT '[]'::jsonb NOT NULL, 
    transcript_clean TEXT DEFAULT '' NOT NULL, 
    attempts INTEGER DEFAULT 0 NOT NULL, 
    heartbeat_at TIMESTAMP WITH TIME ZONE, 
    audio_state TEXT DEFAULT 'none' NOT NULL, 
    audio_delete_after TIMESTAMP WITH TIME ZONE, 
    usage JSONB DEFAULT '{}'::jsonb NOT NULL, 
    processed_at TIMESTAMP WITH TIME ZONE, 
    created_at TIMESTAMP WITH TIME ZONE DEFAULT now() NOT NULL, 
    updated_at TIMESTAMP WITH TIME ZONE DEFAULT now() NOT NULL, 
    CONSTRAINT pk_meetings PRIMARY KEY (id), 
    CONSTRAINT ck_meetings_source CHECK (source IN ('recording', 'upload')), 
    CONSTRAINT ck_meetings_status CHECK (status IN ('uploading', 'queued', 'processing', 'ready', 'failed')), 
    CONSTRAINT fk_meetings_created_by_users FOREIGN KEY(created_by) REFERENCES users (id) ON DELETE SET NULL, 
    CONSTRAINT fk_meetings_project_id_projects FOREIGN KEY(project_id) REFERENCES projects (id) ON DELETE CASCADE, 
    CONSTRAINT uq_meetings_project_id_id UNIQUE (project_id, id)
);

CREATE INDEX ix_meetings_created_by ON meetings (created_by);

CREATE INDEX ix_meetings_project_id ON meetings (project_id);

CREATE INDEX ix_meetings_status ON meetings (status);

CREATE TABLE meeting_pieces (
    meeting_id UUID NOT NULL, 
    seq INTEGER NOT NULL, 
    start_seconds INTEGER NOT NULL, 
    status TEXT DEFAULT 'pending' NOT NULL, 
    body TEXT DEFAULT '' NOT NULL, 
    attempts INTEGER DEFAULT 0 NOT NULL, 
    CONSTRAINT pk_meeting_pieces PRIMARY KEY (meeting_id, seq), 
    CONSTRAINT ck_meeting_pieces_status CHECK (status IN ('pending', 'done', 'failed')), 
    CONSTRAINT fk_meeting_pieces_meeting_id_meetings FOREIGN KEY(meeting_id) REFERENCES meetings (id) ON DELETE CASCADE
);

CREATE TABLE meeting_proposals (
    id UUID DEFAULT gen_random_uuid() NOT NULL, 
    meeting_id UUID NOT NULL, 
    position INTEGER NOT NULL, 
    title TEXT NOT NULL, 
    description TEXT DEFAULT '' NOT NULL, 
    assignee_id UUID, 
    assignee_spoken TEXT DEFAULT '' NOT NULL, 
    due_date DATE, 
    due_spoken TEXT DEFAULT '' NOT NULL, 
    task_list_id UUID, 
    priority SMALLINT DEFAULT 3 NOT NULL, 
    quote TEXT DEFAULT '' NOT NULL, 
    status TEXT DEFAULT 'proposed' NOT NULL, 
    issue_id UUID, 
    decided_by UUID, 
    decided_at TIMESTAMP WITH TIME ZONE, 
    CONSTRAINT pk_meeting_proposals PRIMARY KEY (id), 
    CONSTRAINT ck_meeting_proposals_status CHECK (status IN ('proposed', 'accepted', 'dropped')), 
    CONSTRAINT ck_meeting_proposals_priority CHECK (priority BETWEEN 1 AND 5), 
    CONSTRAINT fk_meeting_proposals_assignee_id_users FOREIGN KEY(assignee_id) REFERENCES users (id) ON DELETE SET NULL, 
    CONSTRAINT fk_meeting_proposals_decided_by_users FOREIGN KEY(decided_by) REFERENCES users (id) ON DELETE SET NULL, 
    CONSTRAINT fk_meeting_proposals_issue_id_issues FOREIGN KEY(issue_id) REFERENCES issues (id) ON DELETE SET NULL, 
    CONSTRAINT fk_meeting_proposals_meeting_id_meetings FOREIGN KEY(meeting_id) REFERENCES meetings (id) ON DELETE CASCADE, 
    CONSTRAINT fk_meeting_proposals_task_list_id_task_lists FOREIGN KEY(task_list_id) REFERENCES task_lists (id) ON DELETE SET NULL
);

CREATE INDEX ix_meeting_proposals_assignee_id ON meeting_proposals (assignee_id);

CREATE INDEX ix_meeting_proposals_decided_by ON meeting_proposals (decided_by);

CREATE INDEX ix_meeting_proposals_issue_id ON meeting_proposals (issue_id);

CREATE INDEX ix_meeting_proposals_meeting_id ON meeting_proposals (meeting_id);

CREATE INDEX ix_meeting_proposals_task_list_id ON meeting_proposals (task_list_id);

ALTER TABLE users ADD COLUMN ai_access BOOLEAN DEFAULT false NOT NULL;
