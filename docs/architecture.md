# Planwise: design

* **Author:** Diwakar Adhikari
* **Date:** 2026-12-01
* **Status:** Version 2. Approved by the owner on 2026-12-01. This version takes in the Goldfish review (`concepts_brief.md`) and the owner's decisions.
* **Requirements:** [`requirements.md`](requirements.md), the owner's original brief, word for word. "The spec" in this document means that file.
* **Review IDs:** B1–B7 (Blockers), M1–M26 (Majors), N1–N12 (Nits) and D1–D14 (decisions) refer to [`concepts_brief.md`](../concepts_brief.md), which holds the full reasoning behind each one.

---

## 1. Context and objective

The company is replacing Jira with a tracker it hosts itself. Planwise serves 20–30 people. Some are developers; others work in marketing, content or operations and don't think in Jira's terms. Every team starts fresh, with nothing imported from Jira.

**Objective:** each team's 3–5 core use cases work in Planwise on one 2 vCPU / 4 GB VM. The stack is fully self-contained and free, and one part-time admin can keep it running.

**How success is judged** (M1, D14):

* "Team" means project.
* At install, Planwise creates a **Planwise feedback** project with two templates, "Our use case" and "Something's missing", and one label per team.
* Team leads file their use cases there before rollout, and close each one when it works in Planwise.
* The owner sets numeric targets and review dates, for example 30, 60 and 90 days after a team's cutover.
* The admin page shows, per team:
  * the share of members active each week (from `user_activity_days`);
  * issues created and closed per week;
  * use cases closed and still open;
  * open "Something's missing" requests.

No telemetry leaves the VM.

## 2. Goals and non-goals

**Goals**

| # | Goal | How it is checked |
|---|---|---|
| G1 | A non-technical user can sign in, create an issue from a template, attach a phone screenshot, find the issue again, and move it on the board, all without training. | Playwright flows, then the pilot team |
| G2 | Typed text is never lost to a session timeout, an edit conflict or an upgrade. | A Playwright test for each case |
| G3 | The security rules hold on every route, for every ID in a request body, and in every background job: 30-minute idle and 8-hour absolute session limits, attachments always sent as `attachment`, Viewers can't write, non-members get 404. | Permission matrix tests, generated from the policy registry (4.1) |
| G4 | The stack fits a 2 vCPU / 4 GB VM with measured headroom. Every container has a memory limit, and Postgres is never the process killed when memory runs out. | Memory is measured in CI from Phase 0 onwards |
| G5 | At most 24 hours of data can be lost. A backup only counts once it has been restored as a test. Off-site copies survive the loss of the VM and of any one key holder. | The backup job's own verification; a restore drill every quarter |
| G6 | A fresh VM can be rebuilt from the README, a release version, one private key, and GitHub access. | Phase 7 exit check: someone other than the author does it |
| G7 | An upgrade is one command. If a migration fails, the old release keeps running. | `scripts/upgrade.sh` tested in CI |
| G8 | The admin learns about anything that needs action within one working day, without reading logs. | Status page and banner (9.6) |
| G9 | Search finds issues by key, by English words, and by Nepali in Devanagari or Latin letters, spelling variants included. Matching stays within one script. | A committed set of sample queries |
| G10 | The only outbound connections at runtime are GitHub (backups and image pulls), SMTP if it is set up, and Let's Encrypt in public-DNS mode. Since 2026-12-04 there is one more, and only after an admin enters keys: the speech and AI services of Meetings and AI (18). | Documented in the README; Caddy only reaches Let's Encrypt when configured to; outside calls are made only from `app/integrations/` |

**Non-goals:**

* **Jira:** no import from Jira, and no copies of Jira's components or versions. (Version 2 also ruled out custom fields, automations, issue links, sub-tasks and time tracking. Simple forms of these were added later: see "Added after version 2" below.)
* **Real-time collaboration:** no WebSockets, presence, co-editing, edit locks or automatic merging of text.
* **Scale and availability:** no high availability, no scaling beyond one VM, no zero-downtime upgrades, and no `alembic downgrade` in production. No point-in-time recovery, and no recovery point shorter than 24 hours.
* **Monitoring:** no telemetry, product analytics, metrics or log stack, and no external monitoring or error-tracking service.
* **Language:** no translated UI and no Bikram Sambat dates.
* **Search:** no search inside comments or file contents, and no matching between Latin and Devanagari script (owner decision O2).
* **Customisation:** no templates editable in the UI, and no muting of individual issues. (Following an issue was added later; it brings its status changes.)
* **Files:** no server-side image processing or previews.
* **Platforms:** no ARM images.
* **Admin limits:** no protection of data from global Admins beyond the audit trail.
* **Email:** delivered at least once, not exactly once.

**Reports (`/reports`):** three reports, built in `api/app/services/report_pages.py`: project status, time by person, and all projects. Each is one response of named tables; the page, the printout and the CSV read that same response, so a figure is worked out once.

* **Two kinds of figure.** *Position* figures (completion, overdue, open bugs, estimates, hours to date) show how things stand when the report is made. *Activity* figures (hours logged, tasks created and finished) follow the chosen period. Planwise keeps no daily history, so no report rebuilds a past day. The default period is the last 30 days in `PLANWISE_TZ`; the longest is one year.
* **Who sees what.** The project status report is open to every member of the project. The two cross-project reports are `user` actions, so the filter lives in the service: they start from `visible_project_ids(actor)`. The time report shows everyone's hours in projects the reader administers, and only the reader's own hours elsewhere.
* **CSV.** One file per report (`….csv` beside each report route), for project admins. Cross-project files hold only the projects the reader administers. Every download writes a `report.csv` audit event with the report name and the period. Cells pass through the same formula guard as the issue export.
* **PDF.** There is no PDF generator. Report pages have print rules (`web/src/app/globals.css`): the app header is hidden, the light palette is pinned, table headers repeat, and the wide report prints landscape. People print to PDF from the browser.
* **Logging.** Each report writes one log line: report name, project count, period, row count and duration.

**Added after version 2:** three of the non-goals above no longer hold. The features of the demo brief (`concepts_brief_zoho_features.md`) were first built on a demo branch (`demo-zoho`) and are now part of Planwise: sub-tasks (one level), "waits for" links between tasks, time logs with a weekly timesheet and approval, per-project custom fields, simple rules that act when a task is created or changes status, and following a task. With them came phases and task lists, project groups, owners and dates, a project gallery, a read-only Gantt chart, pages, teams and a home dashboard. The list of what was built and what was left out is in `docs/zoho-feature-list.md` and the brief. Two larger additions have their own sections: Meetings and AI (18), which ends the "no outside services" rule for those who switch it on, and the help desk (19).

## 3. Architecture

### 3.1 Runtime layout (Docker Compose on one VM)

```
Browser (desktop or phone)
   │  HTTPS :443   (:80 redirects to HTTPS; it also serves /trust in internal-CA mode)
   ▼
caddy    TLS, security headers, body-size limits, request IDs, error pages for 502/503
   ├── /api/*  → api     FastAPI + uvicorn, 2 processes, sync SQLAlchemy
   │                      ├── postgres   the only system of record (D1)
   │                      ├── valkey     job wake-ups and rate-limit counters; nothing durable
   │                      └── attachments volume (only api reads or writes it)
   └── /*      → web     Next.js standalone server; renders pages and sets the CSP nonce, never reads data

worker   RQ SimpleWorker plus a 60 s ticker thread → postgres, valkey, SMTP (optional), speech and AI services (optional, 18)
migrate  one-shot: collation check → connection budget check (3.2) → alembic upgrade head → exits (restart: "no")
backup   postgres:19 image plus age, zstd and gh: nightly verified backup → ./backups and GitHub releases
```

Start order: `postgres` and `valkey` must be healthy → `migrate` must complete successfully → `api`, `worker` and `backup` start → `api` must be healthy → `web` and `caddy` start. Every long-running service uses `restart: unless-stopped`.

**Images** (all pinned by version and digest):

| Service | Image |
|---|---|
| postgres | `postgres:19.0-trixie` |
| valkey | `valkey/valkey:9.2.1-trixie` (BSD licence, O7) |
| caddy | `caddy:2.11.9-alpine` |
| api | built on `python:3.12.16-slim-trixie` |
| web | built on `node:24.23.0-trixie-slim` |
| backup | built `FROM` the same postgres image |

Each built image runs as a fixed non-root user ID. Postgres and Valkey run as their own users.

### 3.2 Memory and connection budget (enforced, M8)

| Service | `mem_limit` | Notes |
|---|---|---|
| postgres | 1 GB | `shared_buffers=256MB`, `work_mem=8MB`, `max_connections=40`, `oom_score_adj=-500` |
| api | 2,560 MB | 2 processes, which use 0.4–1.1 GB together; up to 2 argon2 hashes at a time per process. The limit leaves room for 4 processes (scaling.md) |
| worker | 384 MB | |
| web | 384 MB | |
| valkey | 96 MB | `maxmemory 64mb`, `noeviction`, `--save '' --appendonly no` |
| caddy | 128 MB | |
| backup | 512 MB | Briefly starts a scratch Postgres to verify each dump |
| **Total of limits** | **≈5.0 GB** | Each limit is a ceiling, not what the service uses: together they stay under 2.2 GB in the 30-person load test, which CI checks (`scripts/check-memory.sh`). The total is more than the VM's 4 GB and less than its memory plus the 2 GB swap file the install creates. With `API_MEM_LIMIT=1280m` the total is 3.7 GB |

The limits of the api and postgres services, `shared_buffers` and `max_connections` are settings in `.env` (9.1); the table shows the shipped values. scaling.md has the values for 100–200 people.

Connection pools: api uses 5 connections plus 2 overflow per process (14 at most with the default 2 processes), set with `API_WORKERS`, `DB_POOL_SIZE` and `DB_MAX_OVERFLOW`. The worker has a fixed pool of 3, a migration run uses 2 and the backup 2, for a total of 21. Postgres keeps 3 of its `max_connections` (40, `POSTGRES_MAX_CONNECTIONS`) for the superuser, so 37 are there to be used. `migrate` works out `API_WORKERS x (DB_POOL_SIZE + DB_MAX_OVERFLOW) + 7` and refuses to run, which keeps the stack from starting, when that is more than Postgres allows. The app's database role has `statement_timeout=15s` and `idle_in_transaction_session_timeout=60s`. `migrate` sets `lock_timeout=5s`. Postgres logs queries that take longer than 500 ms.

### 3.3 Backend structure

```
api/app/
  main.py            app factory; middleware: request ID → body limit → session/CSRF → routers
  config.py          pydantic-settings; secrets come only from the environment
  db.py              engine, sessions, pool sizes
  logging.py         JSON-lines logs to stdout; never logs bodies, Markdown or tokens
  core/              errors (one error catalogue), pagination, passwords, tokens, rate limits, Markdown
  authz/             action registry and policy (4.1)
  models/  schemas/  SQLAlchemy 2 models; Pydantic v2 schemas (including versioned JSONB payloads)
  services/          all business logic and all writes
  routers/           thin layer: parse → policy → service → response
  jobs/              worker entry point, ticker, periodic tasks
  migrate.py         collation check, then Alembic
api/alembic/         migrations: additive only once the first production install exists
api/tests/
```

The backend uses sync FastAPI endpoints with sync SQLAlchemy and psycopg 3. Thirty users will never fill the threadpool, and sync code is simpler to test and debug.

### 3.4 Frontend

* Next.js 16 (App Router, `output: "standalone"`), TypeScript, Tailwind 4, shadcn/ui, TanStack Query, and dnd-kit for the board (Phase 3).
* The browser fetches all data from `/api/v1` through Caddy. The Next.js server never calls the API.
* `proxy.ts` does two things. It creates a nonce for each request and sets it both on the forwarded request headers and in the response CSP; the nonce means every page renders dynamically. It also redirects to `/login` when there is no session cookie (it only checks that the cookie exists).
* Fonts are self-hosted and bundled by Next.js, so no page asks another site for one: Inter for Latin text, Noto Sans Mono for keys and code, and Noto Sans Devanagari (`@fontsource-variable/inter`, `-noto-sans-mono`, `-noto-sans-devanagari`).
* **Layout and look.** Every signed-in page uses one frame (`components/app-shell.tsx`): a fixed menu on the left with the main places and the reader's projects, and a top bar with search, Create, the bell and the account menu. On a phone the menu folds behind a button. Colours, radius and fonts are tokens in `app/globals.css`, with a light and a dark set; there is one accent colour, used for actions, links, the current place and progress. Status colours are fixed per meaning and always come with a word or icon. Pages sit on a light grey canvas and content sits in white cards without shadows. Summary figures use `StatStrip` (`components/page.tsx`). `NEXT_TELEMETRY_DISABLED=1` is set at build time and at run time.
* The package lockfile is generated inside the Linux Node container, so it includes the Linux-only native packages (M26).

## 4. Security

### 4.1 Authorization: one action registry (B4, D4)

The roles per project, from least to most, are viewer, member and admin. A global Admin is treated as a project admin in every project.

`authz/registry.py` holds one entry per action:

```
Action("issue.update", resource="issue", lookup=issue_by_project_key_number,
       min_role="member", write=True, owner_rule=None)
```

* **Routes:** every route under `/api/v1` declares its action with `Depends(require("issue.update"))`. The dependency loads the resource through the registry lookup, which joins to the project, and then the caller's membership:
  * no membership → **404**;
  * role too low → **403**;
  * archived project plus a write action → **409** `project_archived`.
* **Public routes:** only `auth.login`, `auth.accept_invite`, `auth.request_reset`, `auth.reset_password` and `health` have no action. `/trust` is served by Caddy, not the API. Routes that need a signed-in user but no project, such as `auth.me`, use actions with `min_role=None`. A test walks `app.routes` and fails on any route without an action that is not on this list.
* **Generated tests:** the permission matrix is generated from the registry:
  * every write action as a Viewer → 403;
  * every action as a non-member → 404;
  * every body field that holds an ID (`status_id`, `sprint_id`, `parent_id`, `label_ids`, the neighbours in a move, `comment_id`, `assignee_id`, mentions, `saved_filter.project_id`) filled with an ID from another project → 404 or 422.
* **Read paths:** every read path starts from `visible_project_ids(actor)` and has its own non-member test. Read paths are: lists, search, My Work, calendar, bell, digest, email jobs, due-soon sweep, dashboard stats, CSV export, epic children, sprint view, running a saved filter, and the two cross-project reports (all projects, time by person).
* **Body IDs:** in services, the assignee and every mentioned user must be members of the project. In the schema, composite foreign keys make a cross-project reference impossible (section 5).

| Action group | Viewer | Member | Project Admin | Global Admin |
|---|---|---|---|---|
| Read project, issues, comments, attachments, history | ✓ | ✓ | ✓ | ✓ |
| Create and edit issues, move cards, comment, upload | – | ✓ | ✓ | ✓ |
| Edit or delete own comments | – | ✓ | ✓ | ✓ |
| Delete others' comments; hide and restore issues | – | – | ✓ | ✓ |
| Statuses, labels, sprints, members, archive, project CSV export | – | – | ✓ | ✓ |
| Reports on screen and in print: project status, all projects, own hours | ✓ | ✓ | ✓ | ✓ |
| Reports: other people's hours in the project; report CSV (audited) | – | – | ✓ | ✓ |
| Create projects, invite/deactivate users, reset links, full export, status page | – | – | – | ✓ |

People who only file requests join as Members (O5). History records every change they make. Since the help desk was added (section 19), someone who only needs help can instead get a **requester** account: `authorize()` refuses a requester every action that is not marked `allow_requester` (their own sign-in, preferences, notifications and the portal), before any role check, and a test walks every route to prove it.

### 4.2 Sessions and CSRF (M12, D10)

* **Passwords:** argon2id with fixed parameters `m=64 MiB, t=3, p=2`, tuned to take under 250 ms per hash on the target VM. A semaphore allows 2 hashes at a time per process.
* **Session tokens:** a random 256-bit token sits in the `__Host-planwise_session` cookie (`HttpOnly; Secure; SameSite=Lax; Path=/`). Only its SHA-256 hash is stored.
* **What counts as activity:** only unsafe-method requests and `POST /api/v1/auth/activity` update `last_activity_at`. The browser sends the activity call at most once a minute while there is keyboard, pointer or scroll input. Plain GETs never count, so a background request can't keep a session alive. A test checks that a client sending only GETs for 31 minutes gets a 401.
* **Deadlines:** every response carries `X-Session-Idle-Deadline` and `X-Session-Absolute-Deadline`. Before a tab shows a warning, it asks the server for the current deadlines with `GET /api/v1/auth/session`, which doesn't count as activity. The idle warning comes 2 minutes before the deadline and has a **Stay signed in** button. A second warning comes 10 minutes before the absolute limit and can't be extended.
* **Expired session on write:** if a write gets a 401, a sign-in dialog opens over the page. After sign-in, the write is sent again with the new CSRF token, as long as the same user signed in.
* **Drafts:** drafts are saved in browser storage, keyed by user ID and issue. They survive an idle sign-out and are cleared on an explicit sign-out.
* **CSRF:** the token is an HMAC of the session ID. `/auth/me` returns it, and the client sends it in `X-CSRF-Token` with every unsafe method. The `Origin` header is checked too. Pages and API share one origin, so there is no CORS.
* **Errors:** the error codes are `session_expired_idle`, `session_expired_absolute`, `csrf_invalid` and `forbidden`. On `csrf_invalid`, the client fetches `/auth/me` again and retries once.
* **Checks before the body is read:** session, CSRF and Origin are checked in ASGI middleware, which runs before the request body is read (B3).
* **Invite and reset links:** tokens travel in the URL fragment (`/accept#token=…`), so they never appear in access logs. The page sends the token in the POST body. Invite tokens expire after 72 hours and reset tokens after 24 hours. Both are single-use and stored only as hashes.
* **After a reset link is used:** the user is notified and all their sessions are revoked. If an admin created the link, `audit_events` records it.

### 4.3 Rate limits (M18)

* **Client IP:** uvicorn trusts `X-Forwarded-For` only from Caddy's fixed address on the compose network (`--forwarded-allow-ips`).
* **Per account:** 5 failed logins in 15 minutes locks the account. The message says when to try again ("Try again after 14:35"), and admins have a **Clear sign-in lock** action.
* **Per IP:** an address is slowed down, never locked out, so an office behind one public IP keeps working.
  * 30 failed logins from one address in 15 minutes start a slow-down of 60 seconds for that address, and the count starts again. Each further slow-down within the hour is twice as long (120 s, 240 s, ...), up to 15 minutes.
  * During a slow-down the address can still sign in every account that has signed in from it successfully in the last 30 days. Any other account gets 429 with `Retry-After` until the slow-down ends. So colleagues at their usual place are not held up by someone's typing mistakes or a broken script, while trying one password on many accounts from one address stays slow. The per-account lock applies as always.
  * Valkey keys: `login:ipfail:<ip>` (count, 15 min), `login:ipstrikes:<ip>` (slow-downs this hour), `login:ipwait:<ip>` (the slow-down), `login:known:<ip>:<email>` (set on each successful login, 30 days).
  * Tests check that people known at an address sign in while others' attempts from it are failing, and that an account new to the address waits.
* **Password hashing and the database:** two password hashes run at a time per API process; the rest queue. No database connection is held while a request waits for or computes a hash (login, change password, accept invite, complete reset), so a wave of sign-ins cannot use up the connection pool.
* **Change password:** 10 tries per person in 15 minutes, then 429 with `Retry-After`.
* **When every database connection is busy:** a request waits up to 10 seconds for one, then gets 503 with `Retry-After: 5`.
* **Writes:** a per-user write limit that normal use never reaches: 120 changes a minute. The parts of a meeting recording (`POST …/meetings/{id}/parts/{seq}`) are not counted in it; they have their own limit of 1200 a minute per person.
* **Response:** 429 with `Retry-After`.
* **When Valkey is down:** login fails closed with 503 "Try again in a minute", and write limits fail open.

### 4.4 Request size and uploads (B3, D5, M15, D12)

* **Caddy body limits:** `request_body max_size` is 26 MB on the two file upload routes, `POST /api/v1/projects/{key}/uploads` and the help portal's `POST /api/v1/portal/desks/{key}/uploads`, and 1 MB everywhere else. The API's middleware applies the same limits again, both to `Content-Length` and while streaming. Both write the sizes in binary units (`26MiB` and `1MiB` in `deploy/caddy/common.caddy`, 26 × 1024 × 1024 bytes in `api/app/config.py`): Caddy reads `26MB` as 26,000,000 bytes, which is less than a 25 MB file.
* **Field limits** (Pydantic): title 255 characters; description and comment 100 KB.
* **Upload handler:** it takes the raw `Request`, with no `UploadFile` or `Form`. It streams the body to a temporary file on the attachments volume and stops at 25 MB. It detects the type, inserts an `attachments` row in the `staged` state, and only then moves the file into place.
  * A staged file can be seen only by the person who uploaded it.
  * Saving an issue or comment claims every `attachment:<uuid>` it references.
  * A sweep deletes unclaimed files after 24 hours.
* **File type detection:** libmagic, using the file's contents. When libmagic says the file is a ZIP, the server opens it: `[Content_Types].xml` marks Office Open XML (DOCX, XLSX, PPTX) and the `mimetype` entry marks OpenDocument. Every rejection logs the detected type.
* **Allowed types:** PNG, JPEG, GIF, WebP, PDF, TXT, CSV, DOCX, XLSX, PPTX, ODT, ODS. MP4 is not allowed (O6). The file input's `accept` attribute lists only these types, so iOS converts HEIC photos to JPEG. The browser checks the type and the 25 MB limit before uploading and shows a progress bar.
* **Serving files:** the server sends every file with `Content-Disposition: attachment`, `nosniff`, `CSP: sandbox`, and its allowed `Content-Type`. Images still show on the page through plain `<img src="/api/v1/attachments/{id}/content">`, because `<img>` ignores `Content-Disposition`. A Phase 3 test checks this in Chromium, Firefox and WebKit.
* **Disk-space guard:** uploads are refused with a plain message when free disk space is under 5 GB or 10 %, whichever is larger. Each user also has a daily upload cap.

### 4.5 Markdown

* Markdown is the stored source (D13). It is rendered on read with markdown-it-py (`html=False`) and sanitised with nh3, both pinned to exact versions. Rendered output is cached, keyed by a hash of the content plus the renderer version.
* Mentions are stored as user-ID tokens and images as `attachment:<uuid>`. Display names and URLs are resolved when the page is rendered.
* `<img>` is allowed only with the `/api/v1/attachments/` path. Links get `rel="noopener noreferrer nofollow"`.

### 4.6 Security headers

| Where | Headers |
|---|---|
| Caddy, every response | `Strict-Transport-Security: max-age=31536000`, `X-Frame-Options: DENY`, `X-Content-Type-Options: nosniff`, `Referrer-Policy: same-origin`, `Permissions-Policy: camera=(), microphone=(self), display-capture=(self), geolocation=()` (the microphone and tab capture are for recording meetings, section 18), `X-Robots-Tag: noindex`, `X-Request-ID` |
| Pages (`proxy.ts`) | `Content-Security-Policy: default-src 'self'; script-src 'self' 'nonce-…' 'strict-dynamic'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; font-src 'self'; media-src 'self'; connect-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'self'; object-src 'none'` |
| API, every response | `Content-Security-Policy: default-src 'none'; frame-ancestors 'none'`, `Cache-Control: no-store` |
| Attachment content | The headers above, plus those listed in 4.4 |

There are no Open Graph tags and the server never fetches a URL that a person typed, so links never get previews and there is no server-side request forgery. The optional Meetings and AI feature (section 18) calls outside services, but only at addresses fixed in the code.

## 5. Data model

**General rules:**

* Primary keys are UUIDs with `gen_random_uuid()` as the default (N1). Every table has `created_at`, and `updated_at` where rows change. All times are stored in UTC.
* Enum-like fields are `text` with `CHECK` constraints. Priority is a `smallint` from 1 to 5 (N2).
* JSONB payloads carry a `schema_version` and are validated by versioned Pydantic models (M20).

**Database roles** (M11, D8), created by the init SQL in Phase 0 and shipped in the backup image for restores:

| Role | Rights |
|---|---|
| `planwise_owner` | Owns the database and schema. Used only by `migrate`. |
| `planwise_app` | `SELECT, INSERT, UPDATE, DELETE` on tables through default privileges. Only `SELECT, INSERT` on `issue_events` and `audit_events`. Never `TRUNCATE`. |
| `planwise_backup` | `pg_read_all_data`, plus `INSERT, UPDATE` on `job_runs` |

```mermaid
erDiagram
  users ||--o{ sessions : "signs in with"
  users ||--o{ user_activity_days : "active on"
  users ||--o{ project_members : "belongs to"
  projects ||--o{ project_members : "has"
  users ||--o{ invites : "sends"
  users ||--o{ password_resets : "for / created by"
  projects ||--o{ statuses : "defines"
  projects ||--o{ labels : "defines"
  projects ||--o{ sprints : "plans"
  projects ||--o{ issues : "contains"
  statuses ||--o{ issues : "status of"
  sprints |o--o{ issues : "includes"
  issues |o--o{ issues : "epic parent of"
  users |o--o{ issues : "assignee / reporter / deleted by"
  issues ||--o{ issue_labels : ""
  labels ||--o{ issue_labels : ""
  issues ||--o{ comments : "has"
  projects ||--o{ attachments : "owns"
  issues |o--o{ attachments : "has"
  comments |o--o{ attachments : "carries"
  users ||--o{ attachments : "uploaded"
  issues ||--o{ issue_events : "history"
  users ||--o{ issue_events : "actor"
  users ||--o{ audit_events : "actor"
  users ||--o{ notifications : "receives / caused"
  issues |o--o{ notifications : "about"
  users ||--|| notification_prefs : "sets"
  users ||--o{ saved_filters : "owns"
  projects |o--o{ saved_filters : "scoped to"

  users {
    uuid id PK
    text email UK "unique on lower(email)"
    text display_name
    text password_hash "argon2id"
    bool is_admin
    bool is_active
    timestamptz deactivated_at
    timestamptz last_login_at
  }
  sessions {
    uuid id PK
    uuid user_id FK
    bytea token_hash UK
    timestamptz last_activity_at "idle 30 min"
    timestamptz expires_at "absolute 8 h"
    timestamptz revoked_at
    text revoke_reason
    inet ip
    text user_agent
  }
  user_activity_days {
    uuid user_id PK,FK
    date day PK
  }
  invites {
    uuid id PK
    text email
    bytea token_hash UK
    uuid invited_by FK
    bool make_admin
    uuid project_id FK
    text project_role
    timestamptz expires_at
    timestamptz accepted_at
    timestamptz revoked_at
  }
  password_resets {
    uuid id PK
    uuid user_id FK
    bytea token_hash UK
    uuid created_by FK "null = self-service"
    timestamptz expires_at
    timestamptz used_at
  }
  projects {
    uuid id PK
    text key UK "fixed after creation"
    text name
    text description
    bool is_archived
    bool sprints_enabled
    bool story_points_enabled
    int done_window_days "board shows Done for N days, default 14"
    int next_issue_number
  }
  project_members {
    uuid project_id PK,FK
    uuid user_id PK,FK
    text role "admin | member | viewer"
  }
  statuses {
    uuid id PK
    uuid project_id FK
    text name
    text category "todo | in_progress | done"
    int position
  }
  labels {
    uuid id PK
    uuid project_id FK
    text name
    text color
  }
  sprints {
    uuid id PK
    uuid project_id FK
    text name
    text goal
    text state "planned | active | completed"
    date start_date
    date end_date
    timestamptz completed_at
  }
  issues {
    uuid id PK
    uuid project_id FK
    int number
    text type "task | bug | story | epic"
    text template_key
    text title
    text description_md
    uuid status_id FK
    smallint priority "1-5"
    uuid assignee_id FK
    uuid reporter_id FK
    date due_date
    smallint story_points
    uuid parent_id FK "epic"
    uuid sprint_id FK
    text rank "COLLATE C"
    tsvector search_vector "generated"
    timestamptz deleted_at
    uuid deleted_by FK
  }
  issue_labels {
    uuid project_id FK
    uuid issue_id PK,FK
    uuid label_id PK,FK
  }
  comments {
    uuid id PK
    uuid issue_id FK
    uuid author_id FK
    text body_md "cleared on delete"
    timestamptz edited_at
    timestamptz deleted_at
    uuid deleted_by FK
  }
  attachments {
    uuid id PK
    uuid project_id FK
    uuid issue_id FK "null while staged"
    uuid comment_id FK
    text state "staged | attached | deleted"
    uuid uploaded_by FK
    text filename
    text storage_key
    text mime_type
    bigint size_bytes
    text sha256
  }
  issue_events {
    uuid id PK
    uuid project_id FK
    uuid issue_id FK
    uuid actor_id FK
    text kind "CHECK list"
    text field
    jsonb old_value "snapshot"
    jsonb new_value "snapshot"
    smallint schema_version
  }
  audit_events {
    uuid id PK
    uuid actor_id FK
    text action
    text target_type
    uuid target_id
    inet ip
    jsonb details
  }
  notifications {
    uuid id PK
    uuid user_id FK
    uuid project_id FK
    uuid issue_id FK
    uuid actor_id FK
    text kind
    jsonb payload
    smallint schema_version
    timestamptz read_at
    text email_state "skipped | pending | digest | sent | failed"
    smallint email_attempts
    timestamptz next_attempt_at
    text last_error
    text dedupe_key
  }
  notification_prefs {
    uuid user_id PK,FK
    text email_mode "off | immediate | daily"
    bool mentions_immediately
  }
  saved_filters {
    uuid id PK
    uuid owner_id FK
    uuid project_id FK
    text name
    jsonb query
    smallint schema_version
  }
  job_runs {
    uuid id PK
    text job
    text period_key
    timestamptz started_at
    timestamptz finished_at
    text status "running | ok | failed"
    jsonb detail
    text error
  }
```

**Constraints that enforce project scoping** (B4). These are safe because issues never move between projects (A5).

* `UNIQUE (project_id, id)` on `statuses`, `labels`, `sprints` and `issues`, and `UNIQUE (issue_id, id)` on `comments`.
* `issues`: composite foreign keys `(project_id, status_id)`, `(project_id, sprint_id)` and `(project_id, parent_id)`. Also `CHECK (NOT (type = 'epic' AND parent_id IS NOT NULL))`.
* `issue_labels`: `(project_id, issue_id) → issues` and `(project_id, label_id) → labels`.
* `attachments`: `(project_id, issue_id) → issues` and `(issue_id, comment_id) → comments`.
* `sprints`: a partial unique index on `(project_id) WHERE state = 'active'`, plus `CHECK ((state = 'completed') = (completed_at IS NOT NULL))`.

**Indexes:**

| Table | Index | Serves |
|---|---|---|
| issues | `(project_id, status_id, rank)`, unique `(project_id, number)`, unique `(project_id, rank) DEFERRABLE` | board, keys, rank collisions (B1) |
| issues | `(assignee_id)` and `(due_date)`, both `WHERE deleted_at IS NULL`; `(sprint_id)`; `(parent_id)` | My Work, calendar, overdue list, sprint view, epics |
| issues | GIN `(search_vector)`; GIN trigram on `title` and on `description_md` | search |
| comments, attachments, issue_labels, notifications | foreign-key indexes (N3) | joins, cascades |
| issue_events | `(issue_id, created_at)` | history |
| notifications | `(user_id, read_at, created_at)`; partial `(next_attempt_at) WHERE email_state IN ('pending','digest')`; partial unique `(dedupe_key)` | bell, email sweep, due-soon de-duplication |
| sessions | unique `(token_hash)`; `(user_id)` | session lookup, revoke all of a user's sessions |
| job_runs | unique `(job, period_key)` | jobs that are safe to run twice |
| statuses, labels | unique `(project_id, lower(name))` | no duplicate names |

**Issue numbers:** the server locks the project row (`SELECT … FOR UPDATE`), runs `UPDATE projects SET next_issue_number = next_issue_number + 1 RETURNING`, and inserts the issue in the same transaction. The same project-row lock protects rank calculation, deleting a status, changing a status's category, and starting or completing a sprint (M23).

## 6. Background work

### 6.1 Jobs (M9, D2)

* **Worker:** RQ 3 `SimpleWorker`. Jobs run in the worker process itself rather than in a forked process, so database connections are never inherited across a fork. Job arguments are IDs only.
* **Ticker:** a thread in the worker queues `tick()` every 60 seconds. `tick()` runs whatever periodic tasks are due, and each one is recorded in `job_runs` with a period key, for example `digest:2026-12-01`. The unique `(job, period_key)` index means a task runs exactly once per period, even after downtime or a duplicate tick.
* **Heartbeat:** the worker writes a heartbeat file. Its healthcheck fails if the last `tick()` finished more than 5 minutes ago.
* **Job retention:** `failure_ttl` is 7 days. Periodic jobs set `result_ttl=0`.
* **If Valkey is lost,** the worker misses at most one minute of wake-ups. Due work is recorded in Postgres, so nothing is lost.

**Periodic tasks** (`api/app/jobs/tasks.py`; times are in `PLANWISE_TZ`, and a daily task that was missed runs as soon as the worker is back that day):

| Task (`job_runs.job`) | What it does | When |
|---|---|---|
| Email sweep (not in `job_runs`) | Sends the emails that are due, with the retries in 6.2 | every tick (60 s) |
| `calendar_reminders` | Calendar reminders whose time has come, to every member of the event's project | every 5 minutes |
| `status_alerts` | Tells the admins about every status check (9.6) that is not OK, once a day for each check and level | hourly |
| `sla_breach_alerts` | One notification per ticket target that is past due and unmet (19) | hourly |
| `prune_job_runs` | Deletes `job_runs` rows older than 90 days, and those of `calendar_reminders` after 7 days | daily, 03:30 |
| `cleanup_auth` | Deletes sessions, invites and password resets 30 days after they expired or were used, and read notifications after 180 days | daily, 03:40 |
| `sweep_uploads` | Deletes uploads that were not attached to anything within 24 hours (4.4) | daily, 03:50 |
| `sweep_meeting_audio` | Deletes meeting recordings past the time an admin chose to keep them, and uploads that were abandoned for 7 days (18) | daily, 04:00 |
| `due_soon` | Due-soon reminders: due within 2 days, one per issue per due date | daily, 07:00 |
| `email_digest` | The daily digest | daily, 08:00 |

**Meeting work** is not a periodic task: the ticker queues one run every 15 seconds, which takes the next meeting that has work to do and does one slice of it (18). It runs in the same worker, so email and reminders wait while a slice runs.

### 6.2 Notifications (M10, M19)

* **Recipients:** the assignee, the reporter, @mentioned users, and anyone who has commented. A status change also goes to the people who follow the issue; a comment does not. The person who made the change is never notified.
* **Email state:** each row's `email_state` is set when it is inserted, from the recipient's preference and whether SMTP is configured.
* **Sending:** only the sweep sends email. It claims rows with `FOR UPDATE SKIP LOCKED`.
* **Retries:** after 1 minute, 5 minutes, 30 minutes, 2 hours and 12 hours, after which the row is marked `failed`. An SMTP login or connection error stops the batch and records one health result.
* **Message-ID:** derived from the notification ID.
* **What the email says:** key, title, who did what, and a link. Never the description or comment text (A13).
* **Permission checks:** the bell, the digest and the email sweep all filter through `visible_project_ids(recipient)`. Someone removed from a project or deactivated stops getting notifications about it at once.

## 7. Search (M14, D11)

Search runs as one SQL statement:

```sql
WHERE project_id IN (visible_project_ids)  AND <filters>
  AND ( search_vector @@ websearch_to_tsquery('simple', :q)
        OR title ILIKE :like OR description_md ILIKE :like     -- with % and _ escaped
        OR :q <% title )                                       -- word_similarity, pg_trgm
ORDER BY greatest(ts_rank(search_vector, websearch_to_tsquery('simple', :q)),
                  word_similarity(:q, title)) DESC, updated_at DESC
LIMIT 50
```

* **How text is stored:** `search_vector` is generated from the title (weight A) and the description (weight B) with the `simple` config, plus an `english` vector so English plurals match. Template prompts left unchanged are removed from the text before it is indexed.
* **Normalising text:** stored text and queries are normalised to NFC, and zero-width joiners (ZWJ, ZWNJ) are removed.
* **Issue keys:** typing a key jumps straight to the issue. Case doesn't matter, and Devanagari digits are converted (`MKT-४२` works).
* **Pagination:** free-text search returns the top 50 results, without a cursor. Filtered lists with no search text use keyset pagination.
  * Three lists are paged with `limit` and `offset` instead, and say how many entries there are in all: `GET /users` and `GET /portal/tickets` in the `X-Total-Count` header, `GET /support/sla-report` in the body's `total`. `offset` is 0 to 1000000; a value outside a parameter's range is a 422. The order of each list ends in an id (or, for the SLA report, desk key, ticket number and target), so pages do not overlap.
  * A cursor is checked like any other input: one the server did not produce is a 422 on `cursor`.
* **In the UI:** search waits until the user pauses typing and until `compositionend` (for input methods). The hint text reads: "Searches keys, titles and descriptions (not comments)".
* **Database locale** (B2): set in Phase 0 through `POSTGRES_INITDB_ARGS`, chosen by the Phase 0 tests:
  * `show_trgm('कार्यक्रम')` returns trigrams;
  * `to_tsvector('simple', …)` splits a committed set of English, Devanagari and Latin-Nepali samples correctly, including `।` and curly quotes.

  `migrate` refuses to run if `datcollversion` differs from `pg_database_collation_actual_version()`. `docs/ops.md` covers the `REINDEX` / `REFRESH COLLATION VERSION` steps.

## 8. Board and editing

* **Rank** (B1, D3):
  * The column is `rank text COLLATE "C" NOT NULL`, using base-62 fractional keys. The key code is a pinned port of the reference fractional-indexing implementation, with its tests.
  * To move a card, the client sends `{status_id, after_id?, before_id?}`. The server locks the project row and computes a key between `after` and the next key after it anywhere in the project, never past `before`.
  * Rebalancing rewrites a project's ranks under `SET CONSTRAINTS … DEFERRED`.
  * Moves that only change rank don't create history entries. New issues go to the bottom of their column.
  * A property test checks that Python's `sorted()` gives the same order as Postgres `ORDER BY rank`.
* **Editing** (M13, D9):
  * `PATCH` sends only the fields that changed, each with the value the user started from. For the description, it sends a hash of the starting text.
  * The server applies every field whose stored value still matches. It returns a 409 only for fields that someone else changed meanwhile, along with their current values.
  * Single-value fields (status, assignee, priority, labels, due date, rank, sprint) are last-write-wins and recorded in history.
  * On a text conflict, the UI keeps the user's text, shows the other version beside it, and offers **Save mine anyway** or **Use theirs**.
* **Freshness** (M22):
  * The board polls every 20 seconds while it is visible. It stops while the tab is hidden and after a 401.
  * The response carries an ETag (built from the visible issue count and the newest `updated_at`), so an unchanged board comes back as a 304.
  * The Done column shows issues from the last `done_window_days`. Each column shows up to 200 cards, with a **Load more** button.
* **Phones** (M16):
  * Touch drag starts after a short press-and-hold.
  * On narrow screens the board shows one column at a time, with a status switcher.
  * Every card has a **Move to…** menu.
  * The calendar becomes an agenda list on narrow screens.
* **Create** (M21): Create opens with template cards (Request, Bug, Content task, Blank). Only the title is required; type, epic, priority and due date sit under **More details**. The editor has Write/Preview tabs and a small toolbar, and pasted or dropped images upload as attachments. Templates live in one data file in code (A16).
* **Errors** (M17): there is one error catalogue with a code, HTTP status, plain-English text and next step for each error. Both the API and the UI use it.
  * **Not found and no access** show the same text, so the message doesn't reveal whether the issue exists: "We can't show MKT-42. It may not exist, or you may not be a member of this project. Ask the person who shared the link, or a Planwise admin, to add you."
  * **Hidden issues:** members see "Deleted by <name> on <date>". Project admins can restore them.
  * **Viewers:** see a "View only" badge, and write controls are hidden from them.
  * **Archived projects:** show a read-only banner.
* **Sprints** (M23):
  * A sprint goes planned → active → completed. A planned sprint can be deleted. A completed sprint is final.
  * Nothing happens automatically when `end_date` passes.
  * "Unfinished" means the issue's status category isn't Done at the moment the sprint is completed. Unfinished issues are carried over, each with an `issue_events` row.
  * Sprints can't be switched off while one is active.
  * Turning a per-project switch off hides the feature but keeps its data and its CSV columns. All code reads the switches through one helper.

## 9. Operations

### 9.1 Configuration

All settings live in `.env`. `.env.example` documents every key. Secrets exist only in `.env`, which is backed up encrypted.

| Group | Keys |
|---|---|
| Site and version | `PLANWISE_DOMAIN`, `CADDY_TLS`, `PLANWISE_TZ`, `PLANWISE_VERSION`, `PLANWISE_IMAGE_PREFIX` |
| Database passwords | `POSTGRES_SUPERUSER_PASSWORD`, `PLANWISE_OWNER_PASSWORD`, `PLANWISE_APP_PASSWORD`, `PLANWISE_BACKUP_PASSWORD` |
| App secret | `PLANWISE_SECRET_KEY` |
| Email (optional) | `SMTP_*` |
| Sizing (scaling.md) | `API_WORKERS`, `DB_POOL_SIZE`, `DB_MAX_OVERFLOW`, `API_MEM_LIMIT`, `POSTGRES_MAX_CONNECTIONS`, `POSTGRES_SHARED_BUFFERS`, `POSTGRES_EFFECTIVE_CACHE_SIZE`, `POSTGRES_MEM_LIMIT` |
| Backups | `BACKUP_AGE_RECIPIENTS`, `BACKUP_GITHUB_REPO`, `BACKUP_GITHUB_TOKEN` |

### 9.2 TLS (M4, O9)

`CADDY_TLS` can be set four ways:

* **An admin email address:** Caddy gets a Let's Encrypt certificate. This needs a public DNS name. The owner allowed this mode (O9), and it is opt-in.
* **`internal`:** Caddy runs its own certificate authority (CA).
  * The root key lives in Caddy's `/data/caddy/pki` folder, which is included in the backups. A restore puts it back before Caddy starts and checks the fingerprint. Without this, the one-year HSTS header would lock every user out after a restore.
  * `http://<host>/trust` serves the root certificate and a one-page guide for Windows, macOS, iOS (both steps), Android, Linux and Firefox, with the fingerprint.
  * A stable internal DNS name is recommended over an IP address.
* **`/path/cert.pem /path/key.pem`:** a certificate the company provides.
* **`off`:** plain HTTP on `PLANWISE_HTTP_PORT`, with no certificate, for a trusted network only (added after version 2). Caddy uses `Caddyfile.http`. The session cookie loses the `__Host-` prefix and the `Secure` flag, which browsers refuse without HTTPS; there is no HSTS header, and the CSP does not ask to upgrade requests. Browsers do not let a page record sound on plain HTTP, so a meeting can be uploaded but not recorded (meetings.md).

### 9.3 Upgrades and rollback (B7, D7)

`scripts/upgrade.sh <version>`:

1. Runs `preflight.sh`: Docker ≥ 20.10.10 and Compose ≥ 2.7, amd64, free disk, `.env` present, last backup under 26 hours old.
2. Sets `PLANWISE_VERSION` and pulls the images.
3. Stops `worker`.
4. Takes a safety dump: `docker compose run --rm backup safety-dump`, keeping the last 3.
5. Runs `docker compose run --rm migrate`. **If this fails, the script stops and the old release keeps running.** The worker is restarted on the old version.
6. Runs `docker compose up -d --wait`, logs the version, and removes images other than the last two versions.

**Migration rules:**

* Migrations are additive only. A drop or rename ships one release after the code stops using the column.
* Each migration runs in one transaction.
* There is no `alembic downgrade` in production.

**Rollback:** run `upgrade.sh <previous>` (migrate finds nothing to do). A release that breaks the additive rule says "rollback = restore" in its notes.

**Release bundle:** `release.yml` attaches a deploy bundle to each GitHub release. It contains the compose file with image digests filled in, `.env.example`, and the scripts.

**After an upgrade:** `/auth/me` returns a build ID. When it changes, the UI shows "Planwise was updated. Reload; your unsaved text is kept."

### 9.4 Backups (W1, B5, B6, M2, M3, M7, D6, O3)

The backup container runs `backup.sh` nightly at 02:00 `PLANWISE_TZ`. The script uses `set -euo pipefail`.

1. **Check free disk.** If there is less than 1.2 × the expected size, record a failure and stop.
2. **Dump the database** with `pg_dump -Fc` (the same major version as the server, B6) inside an exported snapshot. In that same snapshot, record the row count of every table. The unencrypted dump exists only in the container's temporary folder while this run lasts.
3. **Verify:**
   * start a scratch Postgres inside the backup container;
   * `pg_restore --exit-on-error` the dump into it;
   * compare every table's row count with the snapshot counts;
   * compare the Alembic revision with the live one.

   Any difference marks the run as failed.
4. **Archive attachments:** list the files after the dump finishes. The 1st of each month gets a full archive; other nights archive only files not in the current chain. Database and files therefore restore to the same night (O3).
5. **Write a manifest:** app version, Alembic revision, Postgres and `pg_dump` versions, row counts, a sha256 for each part, the attachment chain it needs, and the verification result.
6. **Encrypt and upload.** Everything (dump, attachment archive, manifest, `.env`, Caddy `pki`) is encrypted with `age` to every recipient in `BACKUP_AGE_RECIPIENTS`. The recipients are one key per key holder plus one offline key. Files are split at 1.9 GiB. They are uploaded with `gh release create` to the private backup repo, and the upload is confirmed by reading the release back.
7. **Apply retention,** only after steps 3 and 6 succeed:
   * GitHub keeps 7 daily and 4 weekly database dumps, plus the attachment chains they need (this month's and last month's);
   * the VM keeps the last 2 dumps and the last 3 safety dumps.
8. **Record the result** in `job_runs`, along with the token expiry date read from GitHub's `github-authentication-token-expiration` header.

**Restoring** (`scripts/restore.sh --release <tag> | --file <path> --identity <key>`):

1. Stop api, worker and web.
2. Decrypt the backup and check its checksums.
3. Create the database roles and restore with `--no-owner --role=planwise_owner`.
4. Stop if the dump's revision is unknown to the current code ("deploy vX first").
5. Run `migrate`.
6. Run `planwise_post_restore()`: this revokes all sessions, invites and reset links, and lists users deactivated after the dump date.
7. Restore the attachment chain and Caddy's `pki`.
8. List attachment rows that have no file. The API returns 410 "file not in the last backup" for those.

**Cut by the owner's decisions:**

* **Deferred to Phase 7:** an inbox/vault repo pair that would stop a compromised VM from deleting off-site copies (M3).
* **Kept:**
  * several `age` recipients, each holder's key generated on their own computer and tested once at install;
  * a GitHub machine account for the backup and registry tokens;
  * a scheduled workflow in the backup repo that fails, and so emails its owner, when the newest release is more than 26 hours old;
  * a quarterly restore drill, run by a key holder on a separate machine.

### 9.5 Logs (M6)

* **Docker log rotation:** every service uses `logging: {driver: local, options: {max-size: 20m, max-file: "5"}}`.
* **Format:** api, worker, backup and Caddy write JSON lines.
* **Request IDs:** Caddy sets `X-Request-ID`. The API includes it on every log line and in `error.request_id`, and the UI shows it as "Reference: 7f3a2c".
* **Events logged:**
  * sign-ins, failed sign-ins and why a session ended;
  * invites and password resets;
  * role changes, deactivations and exports;
  * every policy denial, with the real reason (`not_member`, `role_too_low`, `archived`).
* **Never logged:** request bodies, Markdown, cookies or tokens.
* **Cut by the owner's decisions:** the client-error endpoint and CSP report collection.

### 9.6 Status page (M5, shortened by the owner's decision)

`GET /api/v1/admin/status` is global-Admin only and arrives in Phase 1. It runs five checks. Each reports ok, warn or critical, with a one-line fix that links to `docs/ops.md`:

1. **Backups:** time of the last verified backup and upload; days until the token expires.
2. **Worker:** age of the last tick.
3. **Disk:** warn at 80 % full, critical at 90 %, with a breakdown of what uses the space.
4. **Email:** whether SMTP is configured, the last success, the last error, the number of pending messages, and a **Send test email** button.
5. **TLS:** days until the certificate expires; the root fingerprint in internal mode.

A banner shows to global Admins while any check is in warn or critical. Each change of state adds one bell notification, and an email if SMTP is set up (at most one per check per day). The backup repo's age check covers the case where the whole VM is down.

### 9.7 Disk (M7)

The README states a minimum disk size and a growth formula: database plus attachments plus about 2 GB for images and logs, with room for the safety dumps. Attachments grow by roughly 15 GB a year at 30 users × 2 files of 1 MB each per working day. Backups run under `nice` and `ionice`.

## 10. Repository and CI

```
/            docker-compose.yml, .env.example, .gitattributes (eol=lf), README.md
api/         FastAPI app, Alembic migrations, tests, Dockerfile, pyproject.toml, uv.lock
web/         Next.js app, Dockerfile, package.json, package-lock.json
e2e/         Playwright tests, run against the compose stack
deploy/      caddy/ (Dockerfile, Caddyfile, error pages, trust page); postgres/ (init SQL);
             backup/ (Dockerfile, backup.sh, restore-db.sh, workflow template)
scripts/     preflight.sh, upgrade.sh, restore.sh
docs/        requirements.md, architecture.md, ops.md (Phase 7)
.github/     workflows/ci.yml, workflows/release.yml, dependabot.yml
```

**CI** runs on GitHub Actions, with third-party actions pinned to commit SHAs.

* **On every push:**
  * ruff and pytest, with coverage gates (≥ 80 % on `services/` and `authz/` from Phase 1);
  * ESLint, a typecheck and a build for the web app;
  * `pip-audit` and `npm audit --audit-level=high`;
  * the compose file validated with the Compose 2.7.0 binary;
  * Alembic: exactly one head, and `alembic check` reports no difference;
  * an Alembic upgrade on an empty database.
* **On pull requests to `main` and on version tags:**
  * all images built and the full stack started;
  * Playwright end-to-end tests;
  * a backup round trip with the real images;
  * peak memory measured, failing the run above 2.2 GB.
* **On version tags:** `release.yml` pushes the images to GHCR and attaches the deploy bundle.

## 11. Assumptions

| ID | Assumption |
|---|---|
| A1 | One organisation and one VM, with one instance of each service. |
| A2 | The UI is in English only. User-entered text can be English, Nepali in Devanagari, or Nepali typed in Latin letters (A22). |
| A3 | Global Admins see every project (confirmed, Q7). The non-member 404 tests use non-admin users. |
| A4 | Only global Admins create projects. Project Admins add existing users and manage statuses, labels and sprints. |
| A5 | A project key is 2–10 characters (`^[A-Z][A-Z0-9]{1,9}$`) and can't change after creation. Issues never move between projects. |
| A6 | Nothing is hard-deleted from the UI. Hidden issues can be restored. A deleted comment loses its text and keeps a placeholder. A deleted attachment loses its file and keeps its row. |
| A7 | Epics are one level deep. There are no sub-tasks. |
| A8 | Sprints and story points are off by default for each project. A project has at most one active sprint. |
| A9 | New projects start with three statuses: To Do, In Progress and Done. A status can only be deleted after its issues have moved. Every project keeps at least one status in the To Do category and one in Done. |
| A10 | The board refreshes by polling. There are no WebSockets. |
| A12 | The allowed attachment types are listed in 4.4. There are no quotas beyond the disk-space guard and the daily upload cap. |
| A13 | Emails don't include description or comment text. |
| A14 | Deactivating a user, or removing them from a project, ends their access at once. Their name stays in history. Issues assigned to them keep that assignment, are marked "(no longer a member)", and appear in a built-in filter. |
| A15 | Saved filters are private to the user who saved them. |
| A16 | Templates are defined in code and record a `template_key` on each issue. Whether to make them editable is reconsidered after the pilot. |
| A17 | The daily digest goes out at 08:00 `PLANWISE_TZ`. "Due soon" means due within 2 days. |
| A20 | The VM pulls images from a private GHCR, using a classic token with `read:packages` from a machine account (N9). The fallback is `docker compose build` on the VM, which needs swap. |
| A21 | The data isn't confidential. Backups are still encrypted because they contain user emails and password hashes. |

## 12. Risk register

| Risk | Owner | Closed by |
|---|---|---|
| Devanagari words split in the wrong places by the database locale | Author | Phase 0 locale tests (B2) |
| A Valkey, Next.js or RQ major upgrade changes behaviour (RQ 3.0 came out in October 2026) | Author | Pinned versions, Dependabot, CI |
| An expired backup or registry token stops backups or upgrades | Admin | Expiry checks (9.4, 9.6) |
| Key holders lose their keys | Owner | Several recipients, an offline key, and the quarterly drill |
| A compromised VM deletes the off-site backups | Owner | Accepted until Phase 7 (inbox/vault deferred) |
| The disk fills up | Admin | Disk-space guard, warnings, cleanup jobs |
| Teams don't adopt Planwise | Owner | Use cases recorded in the feedback project, a pilot after Phase 5 (O8) |
| GitHub Actions minutes run out on a private repo | Owner | End-to-end tests run only on PRs and tags (13) |

## 13. Cost

The software is all free.

* **GitHub Free, private repos:** 2,000 Actions minutes a month. Unit tests on every push plus end-to-end tests on PRs and tags should stay under that at normal pace. If they don't, make the repo public (it contains no secrets) or buy minutes.
* **GHCR storage:** 4 images × ~150–400 MB, keeping only the most recent versions.
* **Release-asset storage:** dumps are tens of MB. Attachment chains are roughly the size of the attachments volume, times two months.

## 14. Phase plan

Every phase passes the same exit check before it stops for the owner's OK:

* migrations upgrade both an empty database and the previous phase's seeded snapshot;
* `alembic check` reports no difference, and there is a single Alembic head;
* the route-walk test and the permission matrix pass;
* the phase's Playwright flows pass;
* CI builds the images;
* the summary lists what was skipped or remains open.

| Phase | Tables and migrations | API | Screens | Tests added |
|---|---|---|---|---|
| **0** | DB roles, locale, `pg_trgm`, `job_runs` | `GET /api/v1/health` | Shell page with system status | Locale and Devanagari, rank collation, health, error format, body limits, request ID, headers, job idempotency, collation check, backup round trip, e2e smoke, compose 2.7 validation, memory |
| **1** | users, sessions, user_activity_days, invites, password_resets, projects, project_members, audit_events, notification_prefs | auth (login, logout, me, session, activity, invite, accept, reset), projects, members, admin users, admin status | Login, accept invite, reset, projects list, project settings, members, admin users, status page | Policy registry, route walk, matrix (Viewer 403, non-member 404), session timeouts, CSRF, rate limits, audit |
| **2** | statuses, labels, issues, issue_labels, issue_events, notifications (rows only, through `notify()`) | statuses, labels, issues CRUD, PATCH by field, history | Create flow with templates, list view, issue page, history | Body-ID matrix, PATCH conflicts, history snapshots, Markdown sanitising |
| **3** | comments, attachments (staged) | move, comments, mentions, uploads, attachment content | Board with drag, Move to…, comments, mentions, attachments | Rank property, `<img>` in 3 browsers, uploads, OOXML and ODF detection, drag e2e, comment e2e |
| **4** | search_vector, trigram indexes, saved_filters | search, filters, saved filters, My Work, calendar | Search, filters, My Work, calendar or agenda | Team sample queries, normalising, pagination |
| **5** | email columns on notifications | notifications, preferences | Bell, preferences, SMTP test | Outbox states, recipient permission checks, retries, digest idempotency |
| **Pilot** | One team uses Planwise for real, after a restore from GitHub has been tested | | | |
| **6** | sprints, `issues.sprint_id` | sprints, stats, CSV export (streamed, injection-safe, with BOM) | Sprints, dashboard, admin screens, adoption panel | Sprint state rules, export |
| **7** | — | — | Polish | Load test of 30 users during a backup; restore onto a fresh VM by someone other than the author; inbox/vault backups; `docs/ops.md` |

Migrations can be edited until the first production install. After that, they only ever grow.

## 15. Open items

| ID | Item | Needed before |
|---|---|---|
| O1 | Each team's use cases, numeric targets and review dates | Phase 2 |
| O4 | Names of the two key holders, and the GitHub machine account | First production install |
| O8 | Which team runs the pilot | End of Phase 5 |
| O10 | Whether shared computers are common enough to need drafts stored on the server | Phase 2 (default: drafts in the browser) |

The owner settled these on 2026-12-01: O2 (cross-script search is a non-goal), O3 (nightly attachment backups of new files), O5 (requesters join as Members), O6 (no MP4), O7 (Valkey), O9 (Let's Encrypt allowed, opt-in). The owner also accepted the cuts in 9.4, 9.5 and 9.6.

## 16. Glossary

* **age:** a small file-encryption tool. Backups are encrypted to public keys, and only holders of the matching private keys can decrypt them.
* **Composite foreign key:** a foreign key across two columns, for example `(project_id, status_id)`. It makes the database refuse a status from another project.
* **Fractional index (rank):** a short text key that sorts cards. A card can be placed between two others by computing a key between theirs, without renumbering.
* **GHCR:** GitHub Container Registry, which stores the Docker images.
* **Safety dump:** the database dump `upgrade.sh` takes just before a migration.
* **Staged upload:** a file uploaded before its issue or comment is saved. It is visible only to the uploader until it is claimed.
* **`visible_project_ids`:** the one subquery that lists the projects a user may see. Every read query starts from it.
* **Goldfish review:** a review by separate reviewer agents that read only the documents, not the conversation behind them.

## 17. Implementation notes

Where the built system differs from, or adds detail to, the sections above:

| Topic | Design | As built, and why |
|---|---|---|
| Upload type detection (4.4) | libmagic | Signature checks in `app/core/filetypes.py` for the 12 allowed types, opening ZIPs for OOXML and ODF. The allowlist is short, so this rejects the same things (HTML, SVG, scripts, executables, other archives) without a native library. Text that starts like markup is refused even with a `.txt` name. |
| Upload request (4.4) | raw `Request` | Raw body with the URL-encoded file name in `X-Filename`; the browser uses `XMLHttpRequest` for a progress bar. |
| Search fallback (7) | `ILIKE` and trigram index on `description_md` | On `search_body`: the description with unchanged template lines removed, NFC, no zero-width joiners. Otherwise the `ILIKE` fallback would find every item made from a template by its prompt text. |
| Worker heartbeat (9.6) | heartbeat file | The file stays (container healthcheck) and every tick also updates a `job_runs` row, so the API's status page can see the worker. |
| TLS check (9.6) | read by the API | The backup job records the certificate expiry and root fingerprint in its `job_runs` detail; the API container cannot read Caddy's data. |
| Email health (9.6) | — | The sweep records its last result in `job_runs` (`email_health`), shown on the status page. |
| Calendar (2, 4) | list endpoint with a due range | A `/calendar` endpoint (at most two months per request) used by the global and project calendars. |
| UI components (3.4) | shadcn/ui via its CLI | The same shadcn style, written by hand: the CLI's registry is blocked on the build network. Dialogs and selects use native `<dialog>` and `<select>` for built-in accessibility. |
| FastAPI 0.165 | — | Its built-in OpenTelemetry hooks are switched off explicitly (no telemetry). |
| Sign-in page | — | Shows the system status line that the Phase 0 home page had. |

## 18. Meetings and AI (optional, added 2026-12-04)

The owner asked for meeting recording with AI-written minutes and tasks, and accepted that this ends the "no outside services" rule for the people who switch it on. The feature is off until a Planwise admin enters keys. The guide for admins and users is [`docs/meetings.md`](meetings.md); the design review is [`concepts_brief_meetings.md`](../concepts_brief_meetings.md). This section records how it is built.

| Concern | Decision |
|---|---|
| Outside calls | Only from `app/integrations/`. The service addresses are constants; an admin picks from a list and cannot enter a URL. Redirects are not followed. The model is never given tools. |
| Services | Speech to text: Sarvam, OpenAI, Groq. AI: Claude through the `anthropic` SDK; OpenAI, Gemini, Grok and Sarvam through the chat-completions format. |
| Keys | Table `integration_settings`. The key is encrypted with Fernet under a key derived from `PLANWISE_SECRET_KEY` (`core/secretbox.py`) and never returned by the API. A key that cannot be decrypted switches the feature off. |
| Access | Registry actions carry `capability="ai"`. `authorize()` requires a Planwise admin or `users.ai_access`, on top of the member role in the project. The permission tests cover every such route. |
| Upload | The browser sends the recording as numbered parts under 1 MB (`POST …/meetings/{id}/parts/{seq}`), so the request-size limits in 4.4 did not change. A repeated part is acknowledged; a gap is refused with the number the server expects. |
| Storage | Volume `meetings` at `/data/meetings`, mounted in `api` and `worker` only. It is not mounted in the backup container, so recordings are never in backups. |
| Conversion | `ffmpeg` from the `imageio-ffmpeg` package, with `-protocol_whitelist file`: one run writes a 32 kbit/s Opus copy for playback and 29-second 16 kHz WAV pieces for the speech service. |
| Processing | A state machine in Postgres (`meetings.status`, `stage`, one `meeting_pieces` row per piece). The worker runs slices of at most 150 seconds, queued every 15 seconds by the ticker. No database transaction is held across `ffmpeg` or an outside call. A meeting whose heartbeat is older than 20 minutes is picked up again. |
| Model output | Minutes, decisions and tasks come back as one JSON object, checked with Pydantic, with one retry. Mention and attachment tokens are stripped from model text. Owners and task lists are used only on an exact, single match; otherwise the spoken words are kept beside an empty field. |
| Proposals | Table `meeting_proposals`. Each is accepted one at a time through `create_issue`, under the accepting person's own permissions. |
| Limits | Audio hours per month and AI drafts per person per day (`integration_settings`, kind `meetings`); every outside call writes an `ai_usage` row. |
| Deletion | Deleting a meeting removes its rows and files. A daily job deletes recordings past the retention period and uploads abandoned for 7 days. |

Not done: speaker separation, live captions, video, and Claude's server-side refusal fallbacks (the model is chosen by the admin, and a refusal is reported to the user instead).

## 19. Help desk (added 2026-12)

A project can be turned into a service desk. People raise tickets in a portal at `/portal`; each ticket is an ordinary issue plus a `tickets` row. The guides are [`docs/ticketing.md`](ticketing.md) (portal, desks, request types, queue, SLA, internal notes) and [`docs/support-operations.md`](support-operations.md) (clients, support levels, escalation contacts, support reports).

| Part | How it is built |
|---|---|
| Schema | Migrations `0008_ticketing_portal` and `0009_support_operations` (`0010_performance_indexes` adds indexes on `issues`, `issue_events` and `time_logs` only): tables `request_types`, `tickets`, `clients`, `support_levels`, `escalation_contacts`; columns `users.account_type`, `users.client_id`, `invites.account_type`, `invites.client_id`, `projects.service_desk_enabled`, `projects.portal_intro`, `projects.client_id`, `comments.is_internal`. |
| Accounts | `users.account_type` is `staff` or `requester`. The session's `Actor` carries it. Requesters are refused every action without `allow_requester` (4.1) and are never project members. |
| Routes | Portal: `/portal/desks`, `/portal/desks/{key}/tickets`, `/portal/desks/{key}/uploads`, `/portal/tickets`, `/portal/tickets/{issue_key}` (comments, resolve, rating), `/portal/attachments/{id}/content`. Staff: `/projects/{key}/service-desk`, `/projects/{key}/request-types`, `/projects/{key}/queue`, `/issues/{issue_key}/ticket`, `/clients`, `/admin/clients`, `/support/overview`, `/support/desks`, `/support/client-tickets`, `/support/sla-report`, `/support/time-report`. |
| Resources | The portal's resources (`portal_desk`, `portal_ticket`, `portal_attachment`) have their own lookups: a desk is found only while its portal is on, a ticket and its files only by the person who raised it. Everything else reads as 404. |
| Notifications | Kinds `ticket_created`, `ticket_reply`, `ticket_status` and `sla_breached`. `notify()` takes `ticket_issue_id` so that the requester of that one ticket, who is not a member, can be a recipient. A requester's links point into the portal. |
| Jobs | `sla_breach_alerts`, hourly (6.1). |
| Internal notes | `comments.is_internal`. Only the issue page's comment list returns them. The portal, the requester's notifications, the activity log, reports, exports and AI drafts never carry their text. |
| Reports | The support reports live under `/support`. `GET /reports/time` is the Reports area's time by person; the support time report is `GET /support/time-report`. Both leave out rejected time. The overview and the SLA report are worked out in the database: the overview reads one counted row per desk, client, level and status, and the SLA report finds, filters, counts, sorts and cuts its page (`limit`, `offset`, `total`) there, so neither loads the tickets. |
| Web | The `(portal)` route group with its own frame (`components/tickets/portal-shell.tsx`), a simpler sibling of the app's frame. Staff pages: `/support`, `/p/{key}/queue`, `/admin/clients`, the ticket panel on the issue page and the service desk tab in project settings. |
