-- Converted from Alembic revision 0007 (time_log_work_times). Do not edit: migrations are append-only.

ALTER TABLE time_logs ADD COLUMN start_time TIME WITHOUT TIME ZONE;

ALTER TABLE time_logs ADD COLUMN end_time TIME WITHOUT TIME ZONE;

ALTER TABLE time_logs ADD CONSTRAINT ck_time_logs_work_times CHECK (end_time IS NULL OR (start_time IS NOT NULL AND end_time > start_time));
