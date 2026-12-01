-- TaskHub per-database setup. Run as the superuser while connected to the TaskHub database.
-- Static SQL (no psql variables) so tests can run it with any driver. Safe to run again.

DO $$
BEGIN
  EXECUTE format('ALTER DATABASE %I OWNER TO taskhub_owner', current_database());
  EXECUTE format('REVOKE ALL ON DATABASE %I FROM PUBLIC', current_database());
  EXECUTE format('GRANT CONNECT, TEMPORARY ON DATABASE %I TO taskhub_app', current_database());
  EXECUTE format('GRANT CONNECT ON DATABASE %I TO taskhub_backup', current_database());
END
$$;

-- Postgres 15+: the public schema belongs to the database owner (now taskhub_owner).
ALTER SCHEMA public OWNER TO taskhub_owner;
REVOKE CREATE ON SCHEMA public FROM PUBLIC;
GRANT USAGE ON SCHEMA public TO taskhub_app, taskhub_backup;

-- Tables created later by migrations (as taskhub_owner) get these grants automatically.
-- Append-only tables (issue_events, audit_events) revoke UPDATE/DELETE in their migration.
ALTER DEFAULT PRIVILEGES FOR ROLE taskhub_owner IN SCHEMA public
  GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO taskhub_app;
ALTER DEFAULT PRIVILEGES FOR ROLE taskhub_owner IN SCHEMA public
  GRANT USAGE, SELECT ON SEQUENCES TO taskhub_app;
