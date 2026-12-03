-- Planwise per-database setup. Run as the superuser while connected to the Planwise database.
-- Static SQL (no psql variables) so tests can run it with any driver. Safe to run again.

DO $$
BEGIN
  EXECUTE format('ALTER DATABASE %I OWNER TO planwise_owner', current_database());
  EXECUTE format('REVOKE ALL ON DATABASE %I FROM PUBLIC', current_database());
  EXECUTE format('GRANT CONNECT, TEMPORARY ON DATABASE %I TO planwise_app', current_database());
  EXECUTE format('GRANT CONNECT ON DATABASE %I TO planwise_backup', current_database());
END
$$;

-- Postgres 15+: the public schema belongs to the database owner (now planwise_owner).
ALTER SCHEMA public OWNER TO planwise_owner;
REVOKE CREATE ON SCHEMA public FROM PUBLIC;
GRANT USAGE ON SCHEMA public TO planwise_app, planwise_backup;

-- Tables created later by migrations (as planwise_owner) get these grants automatically.
-- Append-only tables (issue_events, audit_events) revoke UPDATE/DELETE in their migration.
ALTER DEFAULT PRIVILEGES FOR ROLE planwise_owner IN SCHEMA public
  GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO planwise_app;
ALTER DEFAULT PRIVILEGES FOR ROLE planwise_owner IN SCHEMA public
  GRANT USAGE, SELECT ON SEQUENCES TO planwise_app;
