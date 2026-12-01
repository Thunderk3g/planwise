-- TaskHub database roles (cluster-wide). Run with psql as the superuser:
--   psql -v owner_pw=... -v app_pw=... -v backup_pw=... -f roles.sql
-- Safe to run again: creates missing roles and resets passwords and settings.
\set ON_ERROR_STOP on

SELECT format('CREATE ROLE %I LOGIN', r)
FROM unnest(ARRAY['taskhub_owner', 'taskhub_app', 'taskhub_backup']) AS r
WHERE NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = r)
\gexec

SELECT format('ALTER ROLE taskhub_owner WITH LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE PASSWORD %L', :'owner_pw') \gexec
SELECT format('ALTER ROLE taskhub_app WITH LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE PASSWORD %L', :'app_pw') \gexec
SELECT format('ALTER ROLE taskhub_backup WITH LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE PASSWORD %L', :'backup_pw') \gexec

-- Migrations must not wait on locks for long (architecture.md 3.2).
ALTER ROLE taskhub_owner SET lock_timeout = '5s';
-- Limits for the application role.
ALTER ROLE taskhub_app SET statement_timeout = '15s';
ALTER ROLE taskhub_app SET idle_in_transaction_session_timeout = '60s';

-- The backup role reads everything and writes only to job_runs (granted in a migration).
SELECT 'GRANT pg_read_all_data TO taskhub_backup'
WHERE NOT pg_has_role('taskhub_backup', 'pg_read_all_data', 'MEMBER')
\gexec
