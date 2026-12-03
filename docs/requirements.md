# Planwise: original requirements

Recorded verbatim from the project owner's brief on 2026-12-01. Answers to clarifying questions and resulting design decisions are in `docs/architecture.md` (sections 4 and 6).

---

Build "Planwise", a self-hosted, simplified Jira-like work tracker for 20–30 users (mix of technical and non-technical people). Fully free and self-contained: no third-party SaaS, no SSO providers, no CDNs, no telemetry. Optimise for simplicity and maintainability over feature count.

## Stack
- Frontend: Next.js (App Router, TypeScript), Tailwind, shadcn/ui, TanStack Query, dnd-kit for drag-and-drop. Self-host all fonts/assets.
- Backend: FastAPI (Python 3.12), SQLAlchemy 2 + Alembic, Pydantic v2.
- DB: PostgreSQL 16; full-text search via tsvector + GIN.
- Background jobs: Arq or RQ on Redis (notifications, email digests).
- Files: local Docker volume, served only through an authenticated API endpoint with Content-Disposition: attachment.
- Deploy: Docker Compose (web, api, worker, postgres, redis, caddy reverse proxy with TLS). .env.example, healthchecks, non-root containers, pinned versions. Must run on one 2 vCPU / 4 GB VM.

## Auth
- Email + password (argon2id). No public signup: admins invite users via one-time invite links (expire in 72h).
- Password reset via email link if SMTP is configured; otherwise admin can reset.
- httpOnly Secure SameSite=Lax session cookies, CSRF protection, rate-limited login, 30-min idle / 8h absolute session timeout.
- Roles: global Admin; per-project Admin / Member / Viewer. Enforce in the backend on every endpoint via one central policy layer; scope every query by project membership. Tests must prove Viewers can't write and non-members get 404 on other projects' issues, comments and attachments.

## MVP features
1. Projects: name, short key (e.g. MKT), members with roles, archive.
2. Issues: type (Task, Bug, Story, Epic), title, Markdown description (sanitised server-side), status, priority, assignee, reporter, labels, due date, optional story points, parent epic, human key (MKT-42).
3. Per-project custom statuses (category: To Do / In Progress / Done), Kanban board with drag-and-drop and ordering.
4. Views: Board, sortable List, "My Work" (assigned to me / due soon), Calendar by due date.
5. Comments with @mentions; attachments (25 MB limit, MIME allowlist, never render SVG/HTML inline).
6. Optional sprints per project: create/start/complete, carry over unfinished issues.
7. Search + filters (project, type, status, assignee, label, priority, due range) and saved filters.
8. Per-issue activity history (append-only).
9. Notifications: in-app bell; optional email via any SMTP server if configured; per-user preferences.
10. Simple project dashboard: counts by status/assignee, overdue list.
11. Admin: invite/deactivate users, manage statuses/labels, CSV export.
12. Friendly UX for non-technical users: plain language, big "Create" button, issue templates (e.g. "Request", "Bug", "Content task"), helpful empty states, mobile-responsive.

## Data model (UUID PKs, timestamps)
users, invites, projects, project_members(role), statuses, labels, sprints, issues (with rank TEXT and search_vector), issue_labels, comments, attachments, issue_events (append-only), notifications, notification_prefs, saved_filters. Index (project_id, status_id), assignee_id, due_date, GIN on search_vector.

## API
REST under /api/v1: auth (login/logout/me/invite/accept/reset), projects + members, statuses, labels, issues (CRUD, move, history), comments, attachments, sprints, search, saved filters, notifications, stats, admin users, CSV export. Cursor pagination, consistent error format, rate limits on auth/write endpoints.

## Security basics
Security headers (CSP, HSTS, X-Frame-Options DENY, nosniff), no link previews/unfurling, secrets only in env, pinned dependencies, pip-audit/npm audit in CI, nightly pg_dump backup container with retention and a documented restore.

## Build plan (stop after each phase, summarise, run tests, wait for owner's OK)
0. Scaffold, Docker Compose, CI, migrations, health checks.
1. Auth, invites, roles, projects, authz policy + permission tests.
2. Issues CRUD, statuses, labels, list view, issue page, history.
3. Kanban drag-and-drop, comments, mentions, attachments.
4. Search, filters, My Work, calendar.
5. Notifications + worker + optional SMTP.
6. Sprints, dashboard, CSV export, admin screens.
7. Hardening, seed/demo data, README with install/upgrade/backup/restore.

Quality: pytest for backend (≥80% on services/authz), Playwright e2e for login, create issue, drag on board, comment, permission denial. No microservices, no GraphQL, no Kubernetes.

---

## Amendment, 2026-12-04

The owner asked for meeting recording with AI-written minutes and tasks, to be used inside the company, and agreed that the "no third-party SaaS" rule above no longer holds for that feature: "remove that part then this can be an optional feature". It is off by default and limited to admins and people an admin names. See `docs/meetings.md`.

The owner also asked for the interface to look as close as possible to Jira; section 3.4 of `docs/architecture.md` describes the current look.
