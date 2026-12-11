-- Converted from Alembic revision 0006 (calendar_end_time). Do not edit: migrations are append-only.

ALTER TABLE calendar_events ADD COLUMN end_time TIME WITHOUT TIME ZONE;

ALTER TABLE calendar_events ADD CONSTRAINT ck_calendar_events_end_time CHECK (end_time IS NULL OR end_time > at_time);
