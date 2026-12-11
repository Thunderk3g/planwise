-- Converted from Alembic revision 0005 (calendar_events). Do not edit: migrations are append-only.

CREATE TABLE calendar_events (
    id UUID DEFAULT gen_random_uuid() NOT NULL, 
    project_id UUID NOT NULL, 
    kind TEXT DEFAULT 'event' NOT NULL, 
    title TEXT NOT NULL, 
    on_date DATE NOT NULL, 
    at_time TIME WITHOUT TIME ZONE, 
    note TEXT DEFAULT '' NOT NULL, 
    remind_at TIMESTAMP WITH TIME ZONE, 
    reminded_at TIMESTAMP WITH TIME ZONE, 
    created_by UUID, 
    created_at TIMESTAMP WITH TIME ZONE DEFAULT now() NOT NULL, 
    updated_at TIMESTAMP WITH TIME ZONE DEFAULT now() NOT NULL, 
    CONSTRAINT pk_calendar_events PRIMARY KEY (id), 
    CONSTRAINT ck_calendar_events_kind CHECK (kind IN ('event', 'reminder')), 
    CONSTRAINT ck_calendar_events_title CHECK (length(title) BETWEEN 1 AND 200), 
    CONSTRAINT fk_calendar_events_project_id_projects FOREIGN KEY(project_id) REFERENCES projects (id) ON DELETE CASCADE, 
    CONSTRAINT fk_calendar_events_created_by_users FOREIGN KEY(created_by) REFERENCES users (id) ON DELETE SET NULL
);

CREATE INDEX ix_calendar_events_project_id_on_date ON calendar_events (project_id, on_date);

CREATE INDEX ix_calendar_events_remind_at ON calendar_events (remind_at);
