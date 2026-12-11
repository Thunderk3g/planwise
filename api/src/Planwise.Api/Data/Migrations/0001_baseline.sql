-- Converted from Alembic revision 0001 (baseline). Do not edit: migrations are append-only.

CREATE EXTENSION IF NOT EXISTS pg_trgm;

CREATE TABLE job_runs (
    id UUID DEFAULT gen_random_uuid() NOT NULL, 
    job TEXT NOT NULL, 
    period_key TEXT NOT NULL, 
    status TEXT NOT NULL, 
    attempts SMALLINT DEFAULT 1 NOT NULL, 
    started_at TIMESTAMP WITH TIME ZONE DEFAULT now() NOT NULL, 
    finished_at TIMESTAMP WITH TIME ZONE, 
    detail JSONB DEFAULT '{}'::jsonb NOT NULL, 
    error TEXT, 
    created_at TIMESTAMP WITH TIME ZONE DEFAULT now() NOT NULL, 
    CONSTRAINT pk_job_runs PRIMARY KEY (id), 
    CONSTRAINT ck_job_runs_status CHECK (status IN ('running', 'ok', 'failed')), 
    CONSTRAINT uq_job_runs_job_period_key UNIQUE (job, period_key)
);

CREATE INDEX ix_job_runs_job_finished_at ON job_runs (job, finished_at);

GRANT INSERT, UPDATE ON job_runs TO planwise_backup;
