# Planwise
* **Author:** Diwakar Adhikari
* **Date:** 2026-12-01

## Overview

Planwise is a self-hosted Jira replacement for 20–30 technical and non-technical users. Teams start fresh, with no Jira import. It runs as one Docker Compose stack (Caddy, Next.js, FastAPI, RQ worker, Postgres 16, Redis, backup) on one 2 vCPU / 4 GB VM. One backend policy layer makes every permission decision. Search covers English, Nepali in Devanagari, and Nepali typed in Latin letters. Encrypted nightly database dumps and weekly attachment archives go to a separate private GitHub repo as release assets. The owner's success test is whether each team's use cases are solved, measured from Planwise's own data.

Seven reviewers each read `docs/architecture.md` (round 3) and `docs/requirements.md` from a different angle. There is no code yet. The owner's fixed constraints were taken as given: the stack, Compose on one 2 vCPU / 4 GB VM, no runtime SaaS except GitHub, no microservices, GraphQL or Kubernetes, and the 8-phase plan. Every recommendation below stays within them.

**Result: 7 Blockers, 26 Majors, 12 Nits.** Five themes account for most of them:

1. Phase 0 settles several database choices that later phases can't change: locale, rank collation, roles, and the `pg_dump` version.
2. Backup and restore are not yet correct. Backups are never verified, the database and attachments restore to different points, and the VM can delete its own off-site copies.
3. Project scoping covers IDs in the URL only. IDs in request bodies and the background jobs are not scoped.
4. Postgres should be the only record for scheduled work and email delivery. Today both depend on Redis, which the design says can be lost.
5. Nothing records each team's use cases, so the owner's success test can't be run.

### Reviewer Status

| Lens | Focus in this run | Status |
|---|---|---|
| egm-design | Cost, resources, failure modes, data integrity, security | completed |
| egm-codebase-details | Observability and operations; accuracy of named libraries and Postgres features | completed |
| egm-zoom-out | Simplicity, scope, problem framing | completed |
| egm-comprehension | End-user and operator experience; undefined terms | completed |
| egm-implementation-readiness | Phase readiness, migrations, version compatibility | completed |
| egm-structural | Maintainability, tech debt, structure of the document | completed |
| egm-inventive-catalyst | Contradictions, inventive transforms, Ideal Final Result | completed |

Every reviewer returned a report on the first attempt, so none was retried.

## Analysis

Findings that several lenses raised are merged into one entry. When lenses gave a merged finding different severities, the entry names both levels and says which one this brief uses. Section and ID references point to `docs/architecture.md`.

### Blocker

#### B1. Board order breaks under the default database collation
* **Lenses:** design, implementation-readiness, structural, codebase-details
* **Affects:** 2.7 Rank, W9, W10, ERD `issues.rank`, unique `(project_id, rank)`
* **Problem:**
  * Base-62 rank keys only sort correctly in byte order (`0-9 < A-Z < a-z`). The official Debian `postgres:16` image creates the database as `en_US.utf8`, which compares letters without regard to case first. Postgres therefore puts `a0` before `Z0`, and Python puts them the other way round. From the first card inserted between two others, `ORDER BY rank` and the server's key calculation disagree.
  * Rank is unique per project, but the neighbours sent by the client are per column. The key "between X and Y" can equal a key held by a card in another column, and the single retry computes the same key and collides again.
  * The rebalance rewrites all ranks in one statement. A non-deferrable unique index is checked row by row, so the rewrite can abort partway.
  * If a rank write increases `issues.version`, every drag or rebalance gives a 409 to anyone editing that issue.
* **Recommendation:**
  * Declare `rank text COLLATE "C" NOT NULL`.
  * Replace the unique index with `UNIQUE (project_id, rank) DEFERRABLE INITIALLY IMMEDIATE`, and defer it during the rebalance.
  * Lock the project row with `SELECT … FOR UPDATE` before computing a rank. This is the row issue numbering already locks. Compute the key between X and the next key after X anywhere in the project, capped at Y, and drop the retry.
  * Rank-only moves don't change `version` and write no `issue_events`. New issues go to the bottom of their column.
  * Use a pinned fractional-indexing port, or copy the reference implementation along with its tests.
  * Add a property test: Python `sorted()` must equal Postgres `ORDER BY rank` on random mixed-case keys.

#### B2. The database locale is fixed in Phase 0 but tested only in Phase 4
* **Lenses:** implementation-readiness, structural, codebase-details, inventive-catalyst
* **Affects:** 2.7 Search ("Open risk"), W12, Phases 0 and 4
* **Problem:**
  * The locale is set when Phase 0 creates the database. Changing it later means dump, recreate and restore.
  * The locale decides how `tsvector` splits Devanagari into words and which characters `pg_trgm` keeps. Under a `C` ctype, `pg_trgm` treats multibyte characters as non-word characters, so Devanagari text gets no trigrams at all.
  * Debian images (glibc) and Alpine images (musl) behave differently.
  * A later image built on a newer glibc can change sort order and corrupt text indexes. Postgres 16 only logs a warning when that happens.
* **Recommendation:**
  * In Phase 0, pick one image variant and set `POSTGRES_INITDB_ARGS`: UTF-8 encoding and a UTF-8 locale chosen by test, never plain `C`.
  * Move the Devanagari test to Phase 0:
    * `show_trgm('कार्यक्रम')` returns trigrams;
    * `to_tsvector('simple', …)` splits a committed set of English, Devanagari and Latin-Nepali samples correctly, including `।` and curly quotes.
  * `migrate` fails when `datcollversion` differs from `pg_database_collation_actual_version()`.
  * The upgrade guide covers `REINDEX DATABASE` followed by `ALTER DATABASE … REFRESH COLLATION VERSION`.

#### B3. An unauthenticated request can fill the disk or memory
* **Lenses:** design
* **Affects:** 2.1, 2.3, 2.4 step 1, 2.5, A12
* **Problem:**
  * Caddy has no default limit on request body size.
  * FastAPI reads and parses the body before it runs dependencies, and the policy check is a dependency. A multipart upload of any size is therefore written to the api container's temp directory before anyone checks the session. That disk also holds Postgres, the attachments and `./backups`.
  * A large JSON body sent to `/auth/login` is read whole into RAM.
  * A description over about 1 MB makes the generated `tsvector` fail with a 500.
* **Recommendation:**
  * Phase 0: in the Caddyfile, set `request_body max_size` to about 26 MB on the upload route and 1 MB everywhere else.
  * Check the session, CSRF token and Origin in ASGI middleware, which runs before the body is read. Keep the per-resource policy in the dependency.
  * Write the upload handler to take `Request` with no `UploadFile` or `Form` parameters. It streams the body to a temp file on the attachments volume, stops at 25 MB, and renames the file into place only after the database insert succeeds. A sweep removes orphaned files.
  * Add Pydantic length limits: title 255 characters, description and comment 100 KB.
  * Test: an oversized request with no session returns 413 and leaves no temp file.

#### B4. IDs in request bodies are not checked against the project
* **Lenses:** design (Blocker), structural (Major). This brief uses Blocker because the gap leaks issue titles across projects, which breaks the requirement to "scope every query by project membership".
* **Affects:** 2.4, ERD `issues`, `issue_labels`, `attachments`, `issue_events`, `saved_filters`, the W9 move request
* **Problem:**
  * `require()` finds the project from the URL path. Nothing says that IDs in the body belong to that project: `status_id`, `sprint_id`, `parent_id`, label IDs, the neighbour cards in a move, `comment_id` on an attachment, the assignee, mentioned users, and the project on a saved filter. The ERD only has single-column foreign keys.
  * Example: a member of projects A and B sets the parent of an A issue to a B epic. B members who are not in A then see the A issue's title on the epic page.
  * An issue given another project's status disappears from every board column.
  * The route-walk test and the permission matrix only test URL paths, so they won't catch this.
  * Step 2 of 2.4 also leaves out several read paths: the bell, dashboard stats, CSV export, epic children, the sprint view and running a saved filter.
* **Recommendation:**
  * Enforce this in the schema now, while the tables are empty:
    * `UNIQUE (project_id, id)` on `statuses`, `labels`, `sprints` and `issues`; `UNIQUE (issue_id, id)` on `comments`.
    * Composite foreign keys `(project_id, status_id)`, `(project_id, sprint_id)` and `(project_id, parent_id)`.
    * A `project_id` column on `issue_labels`, with composite foreign keys to both sides.
    * `attachments (issue_id, comment_id) → comments`.
    * `CHECK (NOT (type='epic' AND parent_id IS NOT NULL))`.
    * A5 (issues never move between projects) makes all of this safe.
  * In the services, check that the assignee and every mentioned user are members of the project.
  * Keep one action registry in `authz/policy.py`. Each entry records the resource type, how the resource is found, the minimum role, whether it is a write, and any owner rule. Generate the route-walk test and the permission matrix from it.
  * List every read path that must start from `visible_project_ids`, and give each one a non-member test.
  * Add matrix rows that put another project's ID in each body field and expect 404 or 422.

#### B5. A broken backup can upload, report healthy, and push every good copy out of retention
* **Lenses:** codebase-details; design, comprehension and inventive-catalyst on parts of it
* **Affects:** 2.9 Backup, W1, W13
* **Problem:**
  * Nothing proves that a dump can be restored.
  * In `pg_dump | age` without `pipefail`, the pipeline returns age's exit status. A failed or truncated dump is therefore encrypted, uploaded and counted as the "last good upload", and the 26 h check stays green.
  * Seven nights later, retention has deleted every copy that could have been restored.
  * The attachments archive has the same gap.
* **Recommendation:**
  * Start the script with `set -euo pipefail`. Dump to a file and check the exit status.
  * Before encrypting:
    * run `pg_restore --list` on the dump;
    * restore it into a scratch database with `--exit-on-error`;
    * compare row counts for users, issues, comments and attachments with counts taken at dump time.

    At this data size this takes seconds.
  * For the attachments archive, compare the file count and total bytes with the `attachments` table.
  * After upload, read back the asset's state and size from GitHub.
  * Retention deletes an old release only after a newer one has passed verification, and never leaves fewer than N verified copies.
  * Record the result in the manifest (M2) and in `job_runs` (M5).

#### B6. `pg_dump` and `pg_restore` are not pinned to the server's major version
* **Lenses:** implementation-readiness, codebase-details
* **Affects:** 2.1 `migrate` and `backup`, 2.9 `restore.sh`
* **Problem:**
  * Debian's `postgresql-client` package is version 15 on bookworm and 17 on trixie.
  * `pg_dump` 15 refuses to dump a version 16 server. `migrate` then fails on the first deploy and `api` never starts.
  * A custom-format dump written by `pg_dump` 17 may not be readable by `pg_restore` 16. Backups would then succeed every night and fail on the day of a restore.
* **Recommendation:**
  * Build the backup image `FROM` the same pinned `postgres:16.x@sha256:…` as the database.
  * Take the safety dump in that image, as a one-shot service that `migrate` depends on. The other option is to install `postgresql-client-16` from the PGDG repository in the api image.
  * `restore.sh` runs `pg_restore` inside the backup image, never on the host.
  * In CI, check that the `pg_dump` major version equals the server's, and run a full dump and restore with the real images.

#### B7. Upgrade start order and rollback are undefined
* **Lenses:** implementation-readiness (Blocker); comprehension, structural and codebase-details (Major). This brief uses Blocker because Phase 0 builds the compose start order, and the only rollback available today loses data.
* **Affects:** 2.1 `migrate`, 2.9 Upgrade, A20, W8
* **Problem:**
  * Only `api` waits for `migrate`. `docker compose up -d` replaces `web`, `worker` and `backup` at the same time, so if the migration fails, new worker code runs against the old schema.
  * There is no rollback rule. The only way back is the safety dump, which loses every write since the deploy.
  * Compose runs the exited `migrate` container again on every `up`, so each `up` adds another safety dump, with no retention limit.
  * The doc doesn't say how the VM gets the compose file, Caddyfile and scripts that match an image version.
  * No `restart:` policy is stated. Compose defaults to `no`, so a crashed service stays down.
* **Recommendation:**
  * Add `scripts/upgrade.sh <version>`. It checks free disk and backup freshness, pulls the images, stops the worker, then runs `docker compose run --rm migrate`.
    * If `migrate` fails, the script stops and the old release keeps running.
    * If it succeeds, the script runs `docker compose up -d --wait` and logs the version.
  * In compose:
    * `api`, `worker` and `backup` depend on `migrate` with `service_completed_successfully`;
    * `web` depends on `api` being healthy;
    * `migrate` has `restart: "no"`; every other service has `restart: unless-stopped`.
  * State the migration rules:
    * **Additive only.** Drops and renames ship one release after the code stops using the column.
    * **One transaction per run.**
    * **No `alembic downgrade` in production.**
    * **Rollback** means `upgrade.sh <previous>` with `migrate` skipped. A release that breaks the additive rule is marked "rollback = restore".
  * `release.yml` attaches a deploy bundle to each release: the compose file with digests filled in, the Caddyfile and the scripts. A `PLANWISE_VERSION` value in `.env` chooses the images.
  * Keep the images of the last two versions and the last three safety dumps on the VM.
  * `/auth/me` returns a build ID. When it changes, the UI shows "Planwise was updated. Reload; your unsaved text is kept."
  * Add `scripts/preflight.sh` to check the minimum Docker and Compose versions.

### Major

#### M1. The success measures can't answer the owner's question
* **Lenses:** all seven
* **Affects:** A23, Q10, Q6, section 5, ERD `users.last_login_at`, `sessions`
* **Problem:**
  * Q10 asks whether each team's use cases are solved, but nothing records what those use cases are.
  * Once Jira is switched off, people have to use Planwise. Weekly active users and issues created then measure that obligation, not whether Planwise fits.
  * "Team" is not in the data model, and a user can belong to several projects.
  * `last_login_at` keeps only the latest login, and sessions will be cleaned up, so past weeks can't be rebuilt.
  * Missing-feature requests have nowhere to be recorded, so they will arrive outside the app.
  * There are no targets and no review dates.
  * If recording starts with the Phase 6 admin screens, the first month of data is lost.
  * The section 5 non-goals were chosen without checking which Jira features the teams use today.
* **Recommendation:**
  * Define team = project.
  * Before Phase 2 fixes the issue model, record for each team the 3–5 things it does in Jira today and the Jira features each depends on. Map each to an MVP feature or to an explicit "no" in section 5.
  * At install, seed a "Planwise feedback" project with two templates, "Our use case" and "Something's missing", and one label per team. Before rollout, team leads file their use cases there; they later close each one as "Works in Planwise". Add a "Something missing?" link to the user menu.
  * In Phase 1, add `user_activity_days(user_id, day)`. Insert a row with `ON CONFLICT DO NOTHING` on each user's first non-background request of the day.
  * Before Jira is switched off, take baseline counts from it: issues created and resolved per project per week over 3 months. This is a count, not an import.
  * The owner sets numeric targets and review dates, for example 30, 60 and 90 days after each team's cutover.
  * The admin page shows, per team: share of members active, issues created and closed per week, use cases closed and open, and open missing-feature requests.

#### M2. The database and attachments restore to different points, and the restore set is incomplete
* **Lenses:** inventive-catalyst (Blocker); zoom-out, design, implementation-readiness, structural, codebase-details, comprehension (Major). This brief uses Major because 2.9 states the 7-day attachment window as an accepted trade-off. It becomes a Blocker if the owner expects W1's claim to hold.
* **Affects:** W1, 2.9 Backup and `restore.sh`, A12
* **Problem:**
  * The database is dumped nightly but attachments only weekly. A restore after losing the VM brings back up to 7 days of attachment rows and Markdown images whose files are gone. That is the defect W1 says it fixes.
  * Dumps don't record the app version or the Alembic revision. `restore.sh` therefore can't refuse a dump newer than the code, or know that an older one needs migrating.
  * Restoring an old database brings back sessions, invites and reset links that were revoked after the dump.
  * Neither `.env` nor the deployed version is in any backup.
  * `restore.sh` only downloads from GitHub. The common case is a healthy VM with a damaged database, which needs a restore from the local copy.
* **Recommendation:**
  * Attachments never change after upload. So each night, after `pg_dump`, archive only the files whose `attachments.created_at` falls between the previous watermark and the dump's start time. Keep a weekly or monthly full archive as the base of the chain. The database and the attachments then share a 24 h recovery point.
  * Write a manifest with each backup: app version, Alembic revision, Postgres and `pg_dump` versions, row counts, a sha256 per part, the attachment archives it needs, and the verification result.
  * `restore.sh` accepts either a local file or a release, then:
    1. creates the database roles;
    2. restores the database;
    3. stops if the dump's revision is unknown to the current code ("deploy vX first");
    4. runs `migrate`;
    5. revokes all sessions, invites and reset links;
    6. lists users deactivated after the dump date, so the admin can check them;
    7. lists attachment rows that have no file.
  * For those rows the API returns 410 "file not in the last backup" instead of a 500.
  * Add an encrypted copy of `.env` to the backup set.
  * If the owner keeps the 7-day attachment window instead, list it as a non-goal and keep the 410 behaviour.

#### M3. The VM can delete its own off-site backups, and the single key is never tested
* **Lenses:** inventive-catalyst, design, comprehension, codebase-details
* **Affects:** W13, 2.9, Q9, A21
* **Problem:**
  * A fine-grained token with Contents read/write can delete releases as well as create them, and the same machine deletes the local copies. A compromised VM, or a bug in the retention script, can remove every copy.
  * There is one key pair, copied to two people and never used. If it is lost, the backups are useless.
  * The doc doesn't say on which machine the key pair is created. Creating it on the VM would contradict W13.
  * GitHub's token form defaults to a 30-day expiry. The 26 h warning fires only after uploads have already failed, and only on the admin page.
  * Tokens tied to one person's account stop working when that person leaves.
* **Recommendation:**
  * The VM uploads to an "inbox" repo and never deletes anything on GitHub. A scheduled GitHub Actions workflow in a second "vault" repo copies new assets and runs retention in both repos. Its token is never on the VM.
  * Encrypt to several `age` recipients:
    * one key pair per key holder, generated on that holder's own computer;
    * one offline key kept in a safe.

    At install, each holder decrypts a test file to prove their key matches.
  * Read GitHub's `github-authentication-token-expiration` response header on every backup call, and warn 14 days before expiry.
  * Use a dedicated GitHub machine account for the backup and GHCR tokens.
  * Once a quarter, a key holder runs a restore drill on a separate machine with `restore.sh --verify`. The admin page shows "Last restore test: <date>" and warns after 90 days.

#### M4. Internal-CA TLS: warnings on first visit, phone setup, and lockout after a restore
* **Lenses:** comprehension, design, implementation-readiness, codebase-details
* **Affects:** 2.9 TLS, 2.8 HSTS, 2.9 Backup
* **Problem:**
  * With `CADDY_TLS=internal`, every user sees a certificate warning until their device trusts Caddy's root certificate.
  * The README plan leaves out Linux and Firefox, which can keep its own certificate store. iOS needs a second trust step.
  * Caddy's root key lives in its data volume, which is not backed up. A restore onto a new VM creates a new root.
  * Browsers that already received the one-year HSTS header then offer no way to proceed. Every user is locked out until each device trusts the new root.
  * If `PLANWISE_DOMAIN` is a bare IP, links and the certificate break when the IP changes.
* **Recommendation:**
  * Add Caddy's `/data/caddy/pki`, encrypted, to the backup set. `restore.sh` restores it before Caddy starts and checks the root fingerprint.
  * Serve the root certificate and a one-page device guide at a fixed plain-HTTP path such as `http://<host>/trust`. This is the only exception to the :80 redirect. The guide covers Windows, macOS, iOS (both steps), Android, Linux and Firefox, and shows the fingerprint.
  * Show the root fingerprint and expiry date on the admin page.
  * Recommend a stable internal DNS name over an IP, and recommend that IT pushes the root certificate to company-managed devices.
  * The owner should confirm that Let's Encrypt mode is allowed, since it contacts an outside service at runtime.

#### M5. Nobody is told when something breaks
* **Lenses:** codebase-details, comprehension, design, zoom-out
* **Affects:** W13, A12, A23 admin page, 2.9 healthchecks
* **Problem:**
  * Outside Swarm, Docker takes no action when a container is `unhealthy` and tells no one.
  * The admin-page warning is seen only when a global admin opens that page.
  * Several failures go unnoticed: a failed backup, a stopped worker, rejected SMTP logins, a filling disk, a failed certificate renewal, an expiring token.
  * If the VM itself dies, nothing on it can report.
  * The doc doesn't say how the API learns the backup container's result.
* **Recommendation:**
  * Add a `job_runs(job, period_key, started_at, finished_at, status, detail, error)` table, unique on `(job, period_key)`. The backup container writes to it with `psql`; worker jobs write through the app.
  * Add an admin-only `GET /api/v1/admin/status`. Each check reports ok, warn or critical, with a one-line fix that links to `docs/ops.md`. Checks:
    * database, Redis, worker heartbeat, scheduler tick;
    * last success of each job;
    * SMTP;
    * free disk;
    * GitHub and GHCR token expiry;
    * TLS certificate expiry;
    * collation version;
    * app version and Alembic revision;
    * restarts in the last 24 h.
  * Tell people when something changes:
    * a banner for global admins while any check is warn or critical;
    * one bell notification per state change;
    * an email on each state change if SMTP is configured, at most once per check per day.
  * Add a check that runs off the VM: a daily scheduled workflow in the backup repo fails if the newest dump release is older than 26 h, and GitHub emails the workflow owner. It reads only release data already on GitHub, so nothing new leaves the VM.

#### M6. There is no logging design
* **Lenses:** codebase-details; design and structural on log rotation
* **Affects:** 2.1, 2.3 `core/`, 2.4, 2.5, 2.7 API conventions, 2.8 CSP
* **Problem:**
  * Nothing says what is logged, in what format, or for how long.
  * Docker's default `json-file` log driver has no size limit.
  * Error responses carry no request ID, so an admin can't match a user's "something went wrong" to a log line.
  * Invite and reset tokens travel in URL query strings, so access logs record live credentials.
  * The 404 shown to non-members hides the real reason from the admin as well as from the user.
  * Failures in the browser leave no trace on the server, for example a React crash or CSP blocking scripts after an upgrade.
* **Recommendation:**
  * Set `logging: {driver: local}` (20 MB × 5 files, compressed) on every service through a YAML anchor.
  * api, worker, backup and Caddy write JSON lines to stdout.
  * Caddy sets `X-Request-ID`. The API puts it on every log line and returns it as a header and as `error.request_id`. The UI shows it as "Reference: 7f3a2c".
  * Never log request bodies, Markdown, cookies, CSRF tokens, passwords or tokens. Move invite and reset tokens into the URL fragment and send them in the POST body.
  * Log these events:
    * logins, failed logins, and why each session ended;
    * invites and resets;
    * role changes, deactivations and exports;
    * every policy denial, with its real reason (`not_member`, `role_too_low`, `archived`).
  * Add `POST /api/v1/client-errors` (rate-limited and size-capped) and a CSP `report-uri`. Both only write to the log, and both go on the public-route list in 2.4.

#### M7. Disk is the scarce resource, and there is no disk budget
* **Lenses:** design, structural, codebase-details, implementation-readiness, comprehension
* **Affects:** 2.1, 2.9 Backup and Upgrade, A12, A20
* **Problem:**
  * No disk size is stated, and everything shares one disk: Postgres data and WAL, attachments (with no quota), `./backups`, safety dumps, images, logs, and Redis snapshots.
  * Estimate: 30 users attaching two 1 MB files a working day adds about 15 GB of attachments a year.
  * The 4 weekly full archives kept on the VM hold 4 more copies of every file. zstd saves little, because PNG, JPEG, PDF and Office files are already compressed.
  * Each weekly upload sends the whole volume again.
  * Nothing deletes expired sessions, used tokens, old notifications, safety dumps or old images.
  * When the disk fills, Postgres stops on the first failed WAL write, and the backups fail at the same moment.
* **Recommendation:**
  * Document a minimum disk size and a growth formula in the README.
  * Local retention: the last 2 dumps, the newest attachment archive and the last 3 safety dumps. GitHub keeps 7 daily and 4 weekly.
  * Build archives as one stream (`tar | zstd -1 | age`, with `pipefail`) and never write an unencrypted copy to disk. Run backups under `nice` and `ionice`.
  * Before each backup, check free space. If it is less than 1.2 × the expected archive size, fail and record the failure.
  * Refuse uploads with a plain message when free space falls below 5 GB or 10 %, whichever is larger. Add a per-user daily upload cap.
  * Warn at 80 % disk use and mark it critical at 90 %, with a breakdown by use.
  * Run Redis with `--save '' --appendonly no`.
  * Run `docker image prune` in `upgrade.sh`.
  * Add a nightly cleanup job:
    * delete sessions and tokens 30 days after they expire or are used;
    * delete read notifications after 180 days.

#### M8. The memory and connection budgets are not enforced
* **Lenses:** design, codebase-details, implementation-readiness, structural; zoom-out rated the connection-pool part Nit. This brief uses Major because an out-of-memory event usually kills Postgres.
* **Affects:** 2.1, 2.3, 2.5, 2.9 healthchecks, CSV export
* **Problem:**
  * argon2-cffi's defaults use 64 MiB per hash. Sync endpoints run in 40 threads per process, so two processes can run up to 80 hashes at once, about 5 GB.
  * Login limits count only failures, so a burst of successful or spread-out attempts is not limited.
  * No container has a memory limit. When memory runs out, the kernel usually kills Postgres, the largest process.
  * SQLAlchemy's default pool is 5 connections plus 10 overflow. Two api processes plus the worker can open more than the 27 connections that `max_connections=30` leaves for applications.
  * A full CSV export built in memory can add hundreds of MB.
  * No swap is planned, except for builds.
  * Memory is first measured in Phase 7, after everything is built.
  * The worker has no HTTP port, and the healthchecks, including what `/health` checks, are not defined.
* **Recommendation:**
  * Fix argon2 parameters in config, for example m=64 MiB, t=3, p=2, aiming for under 250 ms per hash on the target VM. Allow 2 hashes at a time per process.
  * Count all login attempts per IP, not only failures, and add a global login limit.
  * Set `mem_limit` on api, web and worker, and `oom_score_adj: -500` on postgres.
  * Connection pools:
    * api: `pool_size=5, max_overflow=2` per process;
    * worker: 2–3;
    * migrate and backup: 2 each.

    Write the total next to `max_connections`, and raise that to 40 if needed.
  * Set `statement_timeout=15s` and `idle_in_transaction_session_timeout=60s` on the app's database role. `migrate` sets `lock_timeout=5s`. Set `log_min_duration_statement=500ms`.
  * Stream the CSV export with `yield_per` and `StreamingResponse`.
  * Create a 2 GB swap file at install.
  * The public `/api/v1/health` returns only 200 or 503, after a `SELECT 1`. The worker's healthcheck reads its heartbeat age.
  * From Phase 0, measure the full stack's peak memory in CI and fail the job above a set limit.

#### M9. Scheduled jobs live in Redis, which the design says can be lost
* **Lenses:** zoom-out, design, implementation-readiness, structural, codebase-details
* **Affects:** A17, A19, 2.1 Redis, 2.6
* **Problem:**
  * `rq worker --with-scheduler` only releases jobs queued with `enqueue_at` or `enqueue_in`. Repeating schedules need `rq-scheduler` or `rq cron`; each is a separate process, and each keeps the schedule in Redis.
  * A Redis restart can stop the digest, due-soon reminders and email sweep while the stack still reports healthy.
  * A digest missed at 08:00 is never sent, and a scheduler that fires twice sends it twice.
  * The due-soon sweep creates a new notification on every run.
  * RQ's default worker forks a process per job. Database connections carried across a fork fail at random.
  * RQ stores job arguments with pickle, and keeps failed jobs for a year inside a 64 MB Redis.
  * Arq, the fallback in A19, runs async jobs, while 2.3 chose sync services.
  * What happens when Redis is down is not defined.
* **Recommendation:**
  * Keep RQ and drop the Arq fallback.
  * Postgres records what work is due:
    * each job is idempotent per `job_runs(job, period_key)`, for example `digest:2026-12-01`, and catches up after downtime;
    * due-soon reminders use a `dedupe_key` (issue plus due date) with a partial unique index and `ON CONFLICT DO NOTHING`.
  * A ticker thread in the worker queues `sweep()` every 60 s. A separate scheduler service is the fallback if Phase 0 shows the thread doesn't work.
  * Use `SimpleWorker`, or create the database engine after the fork. Job arguments are IDs only.
  * Set `failure_ttl` to 7 days, `result_ttl=0` for periodic jobs, and `maxmemory-policy noeviction`.
  * When Redis is down:
    * a failed enqueue after commit is logged and never returned to the user;
    * login fails closed with 503 "Try again in a minute";
    * write rate limits fail open.
  * The worker healthcheck fails if the last sweep is more than 5 minutes old.

#### M10. One email field covers four states, and two code paths send email
* **Lenses:** design, structural, codebase-details, zoom-out, implementation-readiness
* **Affects:** 2.6, ERD `notifications.emailed_at` and its partial index, A13, A17
* **Problem:**
  * `emailed_at IS NULL` can mean four things: not yet sent, never to be sent (preference off or no SMTP), waiting for the digest, or failing.
  * As a result, the partial index and the every-minute sweep keep every in-app-only row forever, and configuring SMTP later emails the whole backlog at once.
  * The job queued after commit and the sweep can both send the same row.
  * A wrong SMTP password is retried every minute with no limit, which can get the mail account locked.
* **Recommendation:**
  * Decide each row's email handling when it is inserted, from the user's preferences and whether SMTP is configured.
  * Columns: `email_state` (`skipped | pending | digest | sent | failed`), `email_attempts`, `next_attempt_at`, `last_error` and `dedupe_key`. Add a partial index on pending and digest rows.
  * Only the sweep sends email. It claims rows with `FOR UPDATE SKIP LOCKED`; the job queued after commit only wakes it.
  * Retry after 1 min, 5 min, 30 min, 2 h and 12 h, then mark the row `failed`. On an SMTP login or connection error, stop the batch and record one SMTP health result.
  * Derive `Message-ID` from the notification ID. State that each email is sent at least once and may occasionally be sent twice.
  * The admin page shows whether SMTP is configured, the last success, the last error, the pending count and the age of the oldest, and a "Send test email" button.

#### M11. The app's database user can get around "append-only", and admin actions are not recorded
* **Lenses:** design, implementation-readiness, structural, codebase-details
* **Affects:** 2.6, 2.9 migrate, 2.4, W3, ERD
* **Problem:**
  * If `api` and `worker` connect as the image's `POSTGRES_USER`, they are superusers. A superuser can disable the trigger, run `TRUNCATE` (which row triggers don't block), or, after an SQL injection, run shell commands with `COPY … PROGRAM`.
  * `pg_dump` doesn't save roles. Roles added after Phase 0 need manual work on existing volumes, and a restore onto a new VM can fail on owners and permissions.
  * `issue_events` covers issues only. Nothing records invites, deactivations, role changes, reset-link creation, CSV exports or archiving.
  * An admin who creates a reset link can sign in as that user, and nothing shows that this happened.
* **Recommendation:**
  * The Phase 0 init SQL creates three roles:
    * `planwise_owner` owns the schema and is used only by `migrate`;
    * `planwise_app` reads and writes data only, with just `INSERT` and `SELECT` on `issue_events` and `audit_events` (no `UPDATE`, `DELETE` or `TRUNCATE`);
    * a backup role with `pg_read_all_data`.
  * Add `ALTER DEFAULT PRIVILEGES` and a statement-level `BEFORE TRUNCATE` trigger.
  * Ship the same SQL in the backup image, and restore with `--no-owner --role=planwise_owner`.
  * Add an append-only `audit_events` table (actor, action, target, IP, details, created_at), written in the same transaction as each admin action.
  * When a reset link is used, notify the user and revoke all their sessions.

#### M12. Session-timeout behaviour is undefined in cases users will hit
* **Lenses:** comprehension, inventive-catalyst, structural, implementation-readiness
* **Affects:** W2, 2.5, `sessions.last_seen_at`
* **Problem:**
  * "Background requests don't count" needs a way to mark requests. Any query that forgets the marker keeps an abandoned session alive, with no visible error, and breaks the 30-minute rule. TanStack Query refetches on window focus by default, so this is easy to miss.
  * Typing sends no requests, so someone writing for 30 minutes is signed out.
  * Each tab running its own timer can warn or sign the user out while they work in another tab. Phones pause timers in background tabs.
  * "Stay signed in" can't extend the 8-hour limit.
  * Drafts kept in browser storage on a shared computer can reach the next person.
  * After signing in again in one tab, other tabs still hold the old CSRF token. Their next save gets a 403 that looks like a permission error.
  * What happens to a Save pressed after expiry is not defined.
* **Recommendation:**
  * Reverse the rule, so that a missing marker can only end a session early, never keep one alive. Only these requests update `last_seen_at`:
    * unsafe-method requests;
    * an explicit `POST /api/v1/auth/activity`, sent at most once a minute on keyboard, pointer or scroll input.

    Plain GETs never do.
  * Add an API test: a client that sends only GETs for 31 minutes gets 401.
  * Every response returns the idle and absolute deadlines in a header. Use one timer for all tabs, shared over BroadcastChannel and re-checked on `visibilitychange`.
  * Show the idle warning with a "Stay signed in" button. Show a separate warning 10 minutes before the absolute limit, with no extend button.
  * If a write gets a 401, open a sign-in dialog over the page. After sign-in, send the write again with the new CSRF token, provided the same user signed in.
  * Key drafts by user ID and issue ID. Keep them through an idle sign-out; clear them on an explicit sign-out.
  * Use separate error codes: `session_expired_idle`, `session_expired_absolute`, `csrf_invalid` and `forbidden`. On `csrf_invalid`, fetch `/auth/me` again and retry once.

#### M13. One version number per issue turns unrelated edits into conflicts
* **Lenses:** comprehension, zoom-out, design, inventive-catalyst, structural
* **Affects:** W10, W9, W2, ERD `issues.version`
* **Problem:**
  * If `version` increases on every row update (SQLAlchemy's `version_id_col` does this), then any of these makes an open description edit fail with 409: a colleague dragging the card, a label change, a sprint carry-over, or a rank rebalance.
  * "Reload to see their changes" then throws away the typed text.
  * If moves don't increase the version, a form that sends the whole issue undoes the move.
* **Recommendation:**
  * PATCH sends only the changed fields, each with the value the user started from (a hash, for the description).
  * The server applies every field whose current value still matches. It returns 409 only for fields that really changed, together with their current values.
  * Single-value fields are last-write-wins and recorded in history: status, assignee, priority, labels, due date, rank and sprint. Board moves never conflict with text edits.
  * On a conflict, the UI keeps the user's text, shows the other version beside it, and offers "Save mine anyway" (recorded in history) or "Use theirs".
  * Add a Playwright test for this flow.

#### M14. Search: what users can expect is unstated, text is not normalised, and the merged ranking breaks pagination
* **Lenses:** comprehension, zoom-out, inventive-catalyst, codebase-details, structural
* **Affects:** 2.7 Search, W12, A11, A22
* **Problem:**
  * Users who type `kaam` will expect to find `काम`, but every search layer matches within one script only. Q5's answer can be read either way.
  * Spellings of Nepali typed in Latin letters vary more than trigrams can catch: `xa`, `chha` and `cha` share no trigrams.
  * Text that looks the same can be stored differently: a precomposed or decomposed nukta, or the invisible joiners ZWJ and ZWNJ.
  * Nepali keyboards can produce `MKT-४२`, which jump-to-key won't recognise.
  * Merging `ts_rank` with trigram scores needs app code to combine two different scales, and the merged list has no stable cursor for keyset pagination.
  * The trigram `%` operator compares whole strings, so a short query scores near zero against a long description.
  * Template text left in descriptions matches every search for words like "steps".
  * Comments are not searched, and users are not told.
* **Recommendation:**
  * State the goal as matching within the same script, with tolerance for spelling variants. Cross-script matching is a non-goal unless the owner adds it before Phase 4. If added, use a loose Latin search key computed when text is saved, not transliteration at query time.
  * Use one SQL statement:
    * match when `search_vector @@ websearch_to_tsquery('simple', q)`, when `title` or `description ILIKE '%q%'`, or when `q <% title`;
    * order by one expression, such as `greatest(ts_rank(...), word_similarity(q, title))`, then `updated_at`;
    * return the top 50 with no cursor. Filtered lists without free text keep keyset pagination.
  * Index title and description with `gin_trgm_ops`, and escape `%` and `_` in user input.
  * Optionally build the vector as `simple || english` so English plurals match.
  * Normalise stored text and queries to NFC and strip ZWJ and ZWNJ. Key jump converts Devanagari digits and ignores case.
  * Debounce search-as-you-type and wait for `compositionend`.
  * Leave unchanged template prompts out of the index.
  * Show a hint under the search box: "Searches keys, titles and descriptions (not comments)".
  * Test with real sentences from each team, including the `xa` / `chha` variants.

#### M15. Attachments: showing screenshots, uploads before the issue exists, and Office file detection
* **Lenses:** zoom-out, structural, inventive-catalyst, codebase-details
* **Affects:** W5, W4, 2.3 file checks, 2.4, ERD `attachments`, A12
* **Problem:**
  * Browsers apply `Content-Disposition` when a file is opened as a page or downloaded, not when it loads in an `<img>`. W5's fetch-to-`blob:` path therefore adds client code, URL clean-up, and rewriting of the server's HTML, all for a problem that doesn't exist.
  * The Bug template with a pasted screenshot uploads the file before the issue exists, but permission checks hang off the issue.
  * A screenshot pasted into an edit that is then cancelled leaves an orphan file.
  * libmagic reports some DOCX, XLSX, PPTX and ODT files as `application/zip` or `application/octet-stream`, depending on the order of entries inside the file. A12 bans ZIP, so valid Office files are rejected. CSV usually comes back as `text/plain`.
* **Recommendation:**
  * Show images with `<img src="/api/v1/attachments/{id}/content">`.
    * The response keeps `Content-Disposition: attachment`, `nosniff`, `CSP: sandbox` and the allowlisted content type.
    * The sanitiser allows `<img>` only with that path prefix.
    * Remove `blob:` from `img-src`.
  * In Phase 3, a Playwright test checks that a pasted PNG displays in Chromium, Firefox and WebKit. Keep the blob path only if a browser fails.
  * Staged uploads:
    * give `attachments` a required `project_id` and make `issue_id` nullable;
    * add a staged state, visible only to the uploader;
    * saving the issue or comment claims every file it references;
    * a sweep deletes unclaimed files after 24 h.
  * When libmagic says zip, open the file with `zipfile`: `[Content_Types].xml` identifies OOXML, and the `mimetype` entry identifies ODF.
  * Test with files from MS Office, LibreOffice and Google Docs, and log the detected type on every rejection.
  * Set markdown-it-py `html=False`, so that nh3 is a second safeguard rather than the only one.

#### M16. Phone use: dragging on touch screens, photo formats, and the calendar
* **Lenses:** comprehension, inventive-catalyst
* **Affects:** requirement 12, 2.7 board, A12
* **Problem:**
  * On touch screens, dragging a card competes with scrolling, and there is no other way to move a card.
  * iPhone photos are HEIC, which A12 doesn't allow.
  * MP4 screen recordings are not allowed either, and the rejection message is not defined.
  * A month-grid calendar is hard to read on a phone.
* **Recommendation:**
  * Add a press-and-hold delay before a touch drag starts. On narrow screens, show one column at a time with a status switcher.
  * Add a "Move to…" menu on every card and on the issue page. It also helps keyboard users.
  * List only the allowed types in the file input's `accept` attribute, so iOS converts HEIC photos to JPEG. Check this on a real device in Phase 3.
  * Check the file type and the 25 MB limit in the browser before uploading, and show a progress bar.
  * The owner decides whether MP4 is allowed (download only).
  * On narrow screens, show the calendar as an agenda list.
  * Run the board e2e tests at a phone screen size as well.

#### M17. Error states have codes but no wording or next step
* **Lenses:** comprehension
* **Affects:** 2.4 (404/403/409), 2.7 API conventions, 2.5, A6, A14, W3
* **Problem:**
  * A non-member who opens `MKT-42` from a chat message sees "Not found" and will assume the issue was deleted.
  * It is not stated whether members see a hidden issue as 404 or as "deleted by X". Nobody can undo a hide without SQL.
  * Viewers and archived projects will hit 403 or 409 if edit controls are shown to them.
  * Several situations have no defined message: expired invite or reset links, rejected uploads, and 502 errors during an upgrade.
  * It is not stated whether the API's `message` field is meant to be shown to users.
* **Recommendation:**
  * In Phase 1, write one error catalogue (code, HTTP status, plain-English text, next action). The API and the UI both use it.
  * Not found and no access share one text, so it doesn't reveal whether the issue exists: "We can't show MKT-42. It may not exist, or you may not be a member of this project. Ask the person who shared the link, or a Planwise admin, to add you."
  * Members see a hidden issue as "Deleted by <name> on <date>". Project admins get a Restore button and a "Deleted issues" list.
  * Viewers see a "View only" badge, with write controls hidden. Archived projects show a read-only banner.
  * Upload rejections name the 25 MB limit and the allowed types.
  * A Caddy `handle_errors` page for 502 and 503 says "Planwise is restarting. Try again in a minute."
  * The Playwright permission-denial test checks the text shown, not just the status code.

#### M18. Login rate limits can lock out the whole company
* **Lenses:** implementation-readiness, comprehension
* **Affects:** 2.5 rate limits
* **Problem:**
  * Behind Caddy, uvicorn ignores `X-Forwarded-For` unless `--forwarded-allow-ips` includes Caddy's address. Every login then appears to come from one IP, and "20 failures per IP per 15 minutes" blocks everyone.
  * An office whose users share one public IP has the same problem.
  * Anyone can lock a colleague out by typing the colleague's email with a wrong password 5 times.
* **Recommendation:**
  * Put Caddy on a fixed subnet and set `--forwarded-allow-ips` to it.
  * Per-IP limits slow logins down with an increasing delay instead of blocking them.
  * A per-account lockout shows "Try again after 14:35", and admins get a "Clear sign-in lock" action.
  * Test that two users behind one IP can sign in while a third user's attempts are failing.

#### M19. Who gets notified is undefined, and later permission changes are ignored
* **Lenses:** comprehension, inventive-catalyst, structural, zoom-out, design
* **Affects:** 2.6, ERD `notifications`, `notification_prefs`, A13, A14, A17, 2.4 step 4
* **Problem:**
  * "Watchers by role" has no definition, no table and no UI.
  * Recipients are chosen when the change is written. A member removed from a project (rather than deactivated) stays the assignee of their issues.
  * The due-soon sweep, the digest and the email jobs run outside any route, so the route-walk test can't see them, and they keep sending that person titles and due dates.
  * Two behaviours are not stated: whether people are notified of their own changes, and whether due-soon reminders repeat.
  * Removing a member from a project is not defined; A14 covers deactivation only.
* **Recommendation:**
  * Recipients are the assignee, the reporter, @mentioned users and anyone who has commented. Never notify the person who made the change.
  * Drop "watchers by role". Following or muting a single issue is a non-goal unless the owner asks for it.
  * The bell query, the digest and the email jobs all filter through `visible_project_ids(user)`. The due-soon sweep creates notifications only for active, current members.
  * Send one due-soon notification per issue per due date.
  * Define member removal the same way as A14.
  * Test: remove a member, run the sweep and the digest, and open the bell. Expect nothing new, and older items about that project hidden.
  * Extend the non-member tests to every listing route.

#### M20. Data written once has no format version, and history keeps pasted secrets forever
* **Lenses:** implementation-readiness, structural, inventive-catalyst, codebase-details; zoom-out rated the stored-HTML part Nit
* **Affects:** 2.6, A6, A9, ERD `issue_events`, `notifications.payload`, `saved_filters.query`, `issues.description_html`, `comments.body_html`
* **Problem:**
  * `issue_events` rows can never be migrated, so every future history page must read every old row. Yet `kind` is an open list and the content of `old_value` and `new_value` is not specified.
  * Bare IDs lose their meaning when a status is deleted (A9 allows it) or a label is renamed. Notification payloads and saved filters have the same problem.
  * Stored HTML keeps whatever was in force when it was written: the renderer and sanitiser rules, @mention display names and attachment URLs. A later sanitiser fix doesn't clean old rows.
  * If description and comment text is copied into history, a password pasted by mistake stays in the database and in every backup, and the trigger stops even an admin from removing it.
* **Recommendation:**
  * Before Phase 2:
    * fix the list of `kind` values with a CHECK constraint;
    * store snapshots rather than bare IDs, for example `{"id": …, "name": "In review"}`;
    * add a `schema_version`.
  * Define every JSONB format as a versioned Pydantic model, validated on write and on read. A saved filter that refers to deleted IDs drops them and shows a note.
  * The history view shows "changed <field>" for anything it doesn't recognise, and never fails.
  * History records that the description or a comment changed, but not the text.
    * Deleting a comment clears its text and keeps a placeholder row.
    * Deleting an attachment removes the file and keeps the row.
  * Store references in the Markdown: a user-ID token for each mention, and `attachment:<uuid>` for each image.
  * Render and sanitise on read, with a cache keyed by content hash and renderer version, and drop the `*_html` columns.
  * Build `search_vector` from the Markdown.
  * Pin markdown-it-py and nh3 to exact versions.

#### M21. The Create flow still uses Jira terms, and templates and the editor are not specified
* **Lenses:** comprehension, inventive-catalyst
* **Affects:** W11, A16, A8, A4, 2.3 Markdown, 2.4 role table, requirement 12
* **Problem:**
  * Create still shows Task, Story, Epic, parent epic and backlog, terms that marketing and content staff don't use.
  * Template prompts that users leave unchanged become boilerplate in every issue, list preview and search.
  * The editor is not specified. Raw Markdown in a plain text box is unfamiliar to non-technical staff, and pasting an image is not mentioned.
  * Nothing records which template created an issue, so there's no way to tell whether the templates suit each team.
  * The "Request" template implies that people outside a team file requests. But Viewers can't create issues, and Members can edit and move every issue in the project.
* **Recommendation:**
  * Create opens with template cards (Request, Bug, Content task, Blank), each with one line saying when to use it.
  * Title is the only required field. Type, epic, priority and due date go under "More details".
  * Template prompts are placeholder text, or lines removed on save if left unchanged.
  * The editor has Write and Preview tabs and a small toolbar. Pasted or dropped images upload as attachments.
  * Keep A16 (templates defined in code), in one data file, and add `issues.template_key`. Reconsider editable templates after the pilot.
  * The owner decides how requesters get in: either they become Members (no code needed, since A6 history records every change), or a new "reporter" role is added.

#### M22. The board download grows with every Done issue
* **Lenses:** design
* **Affects:** 2.7 Board freshness, A10
* **Problem:**
  * Each open board downloads the whole board every 20 s, and the Done column only grows.
  * A busy project passes 2,000 Done cards within a year. That is about 1 MB of JSON per refresh, rendered by dnd-kit on each phone, even when nothing has changed.
* **Recommendation:**
  * Show only Done issues changed in the last 14 days (configurable per project), with a link to older ones in the list view.
  * Cap each column at about 200 cards, with "Load more".
  * Return an ETag based on the number of visible issues and their latest `updated_at`, and answer unchanged refreshes with 304.
  * Stop polling after a 401 and while the tab is hidden.

#### M23. Sprint states and the per-project feature switches have no defined rules
* **Lenses:** structural, design
* **Affects:** A8, A9, W11, ERD `sprints`, `projects.sprints_enabled`, `story_points_enabled`
* **Problem:**
  * "One active sprint" has no constraint behind it. Two admins starting sprints at the same moment both pass a check written in the service.
  * Two status deletes at the same moment can remove the last two To Do statuses.
  * The allowed state changes are not listed: deleting a planned sprint, cancelling an active one, reopening a completed one, or what happens when `end_date` passes.
  * `completed_at` can disagree with `state`.
  * Carry-over overwrites `issues.sprint_id`, so a sprint's final contents are lost.
  * "Unfinished" is not defined.
  * When a switch is turned off, its data stays but is hidden differently in filters, the dashboard and CSV export, and these will drift apart.
* **Recommendation:**
  * Add a partial unique index on `sprints(project_id) WHERE state='active'`, and `CHECK ((state='completed') = (completed_at IS NOT NULL))`.
  * Allowed changes: planned → active → completed. A planned sprint can be deleted. Completed is final. Nothing happens automatically at `end_date`.
  * Implement the rules in one service function, with a test for each disallowed change.
  * Lock the project row for status delete, status category change, and sprint start and complete.
  * Unfinished means the issue's status category is not Done when the sprint is completed. Carry-over writes one `issue_events` row per issue.
  * Sprints can't be turned off while one is active. Turning a switch off hides the feature but keeps the data and the CSV columns. All code reads the switches through one server-side helper.

#### M24. Phases have no scope list or exit check, and real use starts only after Phase 7
* **Lenses:** implementation-readiness, zoom-out, structural
* **Affects:** requirements.md build plan, section 7, 2.4 item 4, 2.6, 2.9
* **Problem:**
  * An engineer can't tell what a phase must deliver or when it is done.
  * Some phases need work that a later phase builds:
    * 2.6 adds notification rows on every write, but notifications are Phase 5;
    * password reset by email needs Phase 5;
    * the non-member tests for comments and attachments can't exist in Phase 1;
    * `issues.sprint_id` points to a Phase 6 table;
    * the backup container and `restore.sh` belong to no phase, yet Phase 0's `migrate` already needs `pg_dump`.
  * Teams first use Planwise after Phase 7, when nothing is left to adjust.
  * The point after which migrations can no longer be edited is not set.
* **Recommendation:**
  * Add a table with one row per phase: tables and migrations, API routes, screens, new permission-matrix rows, and Playwright flows.
  * Every phase must pass the same exit check:
    * `alembic upgrade head` works on an empty database and on the previous phase's seeded snapshot;
    * `alembic check` shows no differences;
    * there is exactly one Alembic head;
    * the route-walk test passes;
    * the phase's e2e tests pass;
    * CI builds the images.
  * Decide now:
    * Phase 0 runs every service, with a stub worker job, the backup service and `restore.sh`.
    * Phase 2 creates `notifications` and a single `notify()` call; the bell and email come in Phase 5.
    * `sprint_id` is added in Phase 6, and the search columns in Phase 4.
  * No real data goes in before a restore from GitHub has been tested.
  * Plan a pilot with one team after Phase 5, and feed what it finds into Phases 6–7.
  * Migrations may be edited until the first production install; after that they are only ever added.
  * Phase 7 exit: someone other than the author restores onto a fresh VM using only the README and a key.

#### M25. architecture.md has no objective, traceability, risk register or cost
* **Lenses:** structural, design, comprehension
* **Affects:** the whole document; sections 1, 2.1, 5, 7
* **Problem:**
  * The document opens with fixes to a spec that it neither links nor summarises.
  * Against the Heilmeier standard, it has no objective, context, goals, impact, cost or timeline. Metrics appear only in A23.
  * There is no table linking each requirement to a section, a phase and a test.
  * Some requirements are covered thinly:
    * MVP 4: which columns the list sorts by, and how keyset pagination works on joined columns;
    * MVP 10: the dashboard;
    * MVP 12: the UX.
  * There is no endpoint inventory for the route-walk test to check against.
  * Risks are scattered across 2.7, A18, A19, 2.1 and Q9.
  * Cost is not stated:
    * GitHub Actions minutes for a private repo. GitHub Free gives 2,000 a month, and running Playwright against the full stack on every push will go over that.
    * GHCR storage.
    * Release-asset storage.
* **Recommendation:**
  * Reorder the document:
    1. context and objective, with a link to requirements.md;
    2. goals and non-goals;
    3. traceability table;
    4. architecture;
    5. data model;
    6. design decisions (the W table, renamed);
    7. assumptions;
    8. risk register, with an owner and the phase that closes each risk;
    9. cost;
    10. phase plan with exit tests;
    11. question log.
  * Add an endpoint inventory that lists the policy action for each route.
  * Run e2e tests and image builds only on pull requests to main and on version tags.
  * Name a maintainer and an update schedule for dependency and security releases. Turn on Dependabot for pip, npm, Docker and Actions.

#### M26. The dev machine, CI and the VM run different Docker, Compose and platform versions
* **Lenses:** implementation-readiness
* **Affects:** A18, A20, W8, 2.9, 2.10
* **Problem:**
  * CI uses the current Compose. Features newer than 2.7 therefore pass CI and then fail on the dev machine, for example `include`, `depends_on.required`, `depends_on.restart` and `start_interval`.
  * No minimum Docker version or CPU type is stated for the VM, and CI builds amd64 images only.
  * A `package-lock.json` created on Windows can leave out Linux-only packages (Tailwind v4 oxide, lightningcss, `@next/swc`), and `npm ci` then fails in the Linux build.
  * Shell scripts saved with Windows line endings (CRLF) fail inside containers.
  * `python-magic` and RQ don't run directly on Windows.
  * Non-root containers can't write to host folders owned by root, such as `./backups`.
* **Recommendation:**
  * In CI, validate the compose file with the Compose 2.7.0 binary.
  * State the VM requirements: Docker Engine 20.10.10 or newer, Compose 2.7 or newer, and amd64 unless multi-architecture builds are added.
  * The dev machine needs only Docker and git. Tools run in a compose `dev` profile, and the lockfile is generated inside the Node container.
  * Add a `.gitattributes` file containing `* text=auto eol=lf`.
  * Give each image a fixed user ID. Use named volumes, or have the install step `chown` host folders.

### Nit

* **N1. UUIDv7 has no built-in source.**
  * Lenses: zoom-out, implementation-readiness, codebase-details. Affects: section 3.
  * Postgres 16 has no `uuidv7()` (it arrives in 18), and Python 3.12 has no `uuid7()` (it arrives in 3.14).
  * Use `gen_random_uuid()` as the column default; keyset pagination already sorts on (sort key, id). Or name `uuid-utils` and generate IDs in the app everywhere, including migrations and seed data.
* **N2. `priority` stored as text sorts alphabetically.**
  * Lenses: structural. Affects: ERD `issues.priority`.
  * Sorting gives "high, highest, low, lowest, medium". Use a `smallint` from 1 to 5, with the labels in code.
* **N3. Indexes and ERD lines are missing.**
  * Lenses: structural. Affects: section 3 indexes table and ERD.
  * Postgres doesn't index foreign keys automatically. Add indexes on `comments(issue_id)`, `attachments(issue_id)`, `issue_labels(label_id)` and `notifications(issue_id)`.
  * Add relationship lines for `issue_events.project_id`, `issue_events.actor_id`, `notifications.actor_id`, `attachments.uploaded_by` and `password_resets.created_by`.
  * Complete the "new columns" list.
* **N4. Open questions are shown as answered.**
  * Lenses: structural. Affects: header, sections 6 and 7.
  * The header says all questions are answered, but Q1 is unanswered and Q9 names no key holders. Move both to an open-items list.
* **N5. 2.2 cites a server-side rendering requirement that doesn't exist.**
  * Lenses: comprehension, zoom-out, structural. Affects: 2.2.
  * requirements.md doesn't ask for server-side rendering. Justify the Next.js server by the per-request CSP nonce instead.
* **N6. Some terms are undefined.**
  * Lenses: comprehension. Affects: 2.1, 2.2, 2.6, A8, A14, section 7.
  * Undefined terms: "the spec", "page shells", "notification outbox", "backlog", "built-in filter", full versus project CSV export, "safety pg_dump", "Goldfish review", `proxy.ts`, `age`.
  * Link requirements.md at the top and add a short glossary.
* **N7. Exact versions are not named.**
  * Lenses: implementation-readiness, codebase-details. Affects: A18, 2.2, A17.
  * 2.2 relies on Next.js 16's `proxy.ts`; Next.js 15 calls it `middleware.ts`. Name Next.js 16.x and the Node major version.
  * Redis 7.4 and later are licensed under RSAL/SSPL, and 8.x adds AGPLv3. The owner should confirm which counts as "fully free".
  * Slim images may lack time-zone data. Add `tzdata`, and use `PLANWISE_TZ` for the digest, due-soon, overdue and "today".
* **N8. Two nonce CSP details are missing.**
  * Lenses: codebase-details. Affects: 2.2, 2.8.
  * The nonce must be set on the forwarded request headers as well as on the response. A nonce CSP also makes every page render dynamically. State both.
* **N9. The GHCR token type will trip up a newcomer.**
  * Lenses: comprehension, implementation-readiness, codebase-details. Affects: A20.
  * GHCR has required a classic token with `read:packages`, so a newcomer who creates a fine-grained token can't pull images.
  * Confirm in Phase 0, document it, use the machine account, and track the token's expiry.
* **N10. The GitHub release calls are hand-written.**
  * Lenses: zoom-out, codebase-details. Affects: 2.9.
  * Upload, list, delete and file splitting are all written by hand with curl. Deleting a release through the REST API leaves its tag behind, and creating a release needs at least one commit in the repo.
  * Put the `gh` CLI in the backup image (`gh release create`, `upload`, `list`, `delete --cleanup-tag`) and give the backup repo an initial commit.
* **N11. The notification settings are a full matrix.**
  * Lenses: zoom-out. Affects: ERD `notification_prefs`.
  * Five kinds times two channels makes a Jira-style settings page that few people will open.
  * Keep the table, with one row per user: in-app notifications always on; email off, immediate or daily, with an optional override for mentions and assignments.
* **N12. The Inter font is optional.**
  * Lenses: zoom-out. Affects: W7, W12.
  * "Self-host all fonts" rules out CDNs; it doesn't require shipping fonts. A system font stack covers Latin text.
  * Keep the self-hosted Noto Sans Devanagari for devices without a Devanagari font, and keep the CSV byte-order mark.

### Inventive contradictions

Each row is a trade-off that the design treats as unavoidable, and a way to remove it.

| # | Contradiction | Design's current answer | Transform | Finding |
|---|---|---|---|---|
| 1 | Back up attachments rarely, to limit upload size, versus restore files and database to the same point | Compromise: weekly archive, nightly dump | Segmentation by immutability: a nightly archive of only the new files, using a `created_at` watermark | M2 |
| 2 | Short idle timeout versus long uninterrupted typing | Partial: background requests excluded, but how is not defined | Separation by condition: real input counts, timers don't; the server's clock is the only one | M12 |
| 3 | Detect overwrites versus let people finish their edits | Compromise: one version per issue | Segmentation to field level | M13 |
| 4 | Files never served inline versus screenshots visible on the page | Resolved, but more complex than needed (blob URLs) | `<img>` ignores `Content-Disposition`; staged uploads let a file exist before its issue does | M15 |
| 5 | No stemming, to protect Nepali, versus matching English word forms | Partial: trigrams | Separation in space: a `simple || english` vector, ranked by one query | M14 |
| 6 | The VM must write off-site versus a compromised VM must not be able to destroy off-site copies | Not addressed | Intermediary: an inbox repo plus a vault repo copied by Actions | M3 |
| 7 | Private key kept off the VM versus backups that can be recovered | Compromise: one key, two holders, never tested | Segmentation: one recipient per holder plus an offline key; quarterly drill | M3 |
| 8 | Success measured from Planwise's own data versus "use case solved" being a judgement | Compromise: usage proxies | Self-service: use cases filed as issues and closed by team leads | M1 |
| 9 | History nobody can change versus removing a password pasted by mistake | Not addressed | Segmentation: history records facts, not content | M20 |
| 10 | Simple UI versus Jira's feature set | Partial: per-project switches | Separation by condition: the template decides which fields show; the rest sit under "More details" | M21 |
| 11 | Recipients chosen at write time versus permissions that change later | Partial | Separation in time: create at write, check permission at read and send | M19 |
| 12 | Redis "can be lost" versus schedules kept in Redis | Not addressed; the doc contradicts itself | Prior action: Postgres holds due work and duplicate-prevention keys, and Redis only wakes the worker | M9 |

### Ideal Final Result

Each team's agreed use cases work in Planwise on one 2 vCPU / 4 GB VM. The system, not the users or the admin, carries the cost of every safety rule:

* a timeout never costs typed text;
* files stay download-only and still show on the page;
* a word is found within its script however it was spelled;
* backups prove they can be restored;
* teams record Planwise's success by closing their own use-case issues inside it.

## Goals vs. Non-Goals

**Goals**

* **Success.** Each team's 3–5 listed use cases work in Planwise. This is checked from Planwise's own data at owner-set review dates (for example 30, 60 and 90 days after cutover) against owner-set targets. Recording starts in Phase 1.
* **Non-technical users.** Without training, a non-technical user can:
  * sign in;
  * create an issue from a template;
  * attach a screenshot from a phone;
  * find the issue again in the script they typed it in;
  * move it on the board.
* **No lost text.** Typed text is never lost to session expiry, an edit conflict or an upgrade. Each case has a Playwright test.
* **Security rules hold everywhere.** These hold on every route, for every ID in a request body, and in every worker job:
  * 30-minute idle and 8-hour absolute session limits;
  * attachments always sent as `Content-Disposition: attachment`;
  * Viewers can't write;
  * non-members get 404.
* **Resource limits.** The stack fits one 2 vCPU / 4 GB VM, with measured headroom, a memory limit on every container, and a documented disk budget. Postgres is never the process killed when memory runs out.
* **Backups.**
  * At most 24 h of database changes and attachments can be lost.
  * A backup counts as good only after it has been verified as restorable.
  * The off-site copy survives loss of the VM, a takeover of the VM, and loss of any one key holder.
  * A restore drill is run and recorded every quarter.
* **Recovery.** A fresh VM can be restored using only the README, the release version, one private key and GitHub access.
* **Upgrades.** An upgrade is one command. A failed migration leaves the previous release running. Migrations are additive, so releases roll forward.
* **Alerts.** The admin learns of any condition that needs action within one working day, without reading logs or running docker commands.
* **Search.** Search finds issues by key, by English words, and by Nepali in Devanagari or Latin letters within the same script, including spelling variants. It is checked against a committed set of sample queries chosen in Phase 0.
* **Outbound connections.** The only outbound connections at runtime are listed: GitHub (backups and image pulls), SMTP if configured, and Let's Encrypt in public-DNS TLS mode only, if the owner confirms it.

**Non-Goals**

* **Jira.** No import, and no parity with custom fields, workflow automation, issue links beyond the epic parent, sub-tasks, components, versions or time tracking.
* **Real-time collaboration.** No WebSockets, presence, co-editing, edit locks or automatic text merging.
* **Availability.** No high availability, no scaling past one VM, no upgrades without downtime, and no `alembic downgrade` in production.
* **Recovery point.** No point-in-time recovery, and no recovery point under 24 h.
* **Monitoring.** No telemetry, no product analytics, no metrics or log stack, and no external monitoring, APM or error-tracking SaaS.
* **Language.** No UI translation and no Bikram Sambat dates.
* **Search scope.** No search of comments or file contents. No cross-script (Latin ↔ Devanagari) search unless the owner adds it before Phase 4.
* **Templates and notifications.** No UI-editable templates in the MVP. No per-issue follow or mute. Email is delivered at least once, not exactly once.
* **Images.** No server-side image processing or previews.
* **Platforms.** No ARM or multi-architecture images unless the owner asks for them.
* **Admins.** No protection of data from global admins beyond the audit trail.

## Alternatives Weighed

| Option | Rejected because |
|---|---|
| Static Next.js export served by Caddy, with no `web` container | A per-request CSP nonce needs a server for every page. A static export would need `'unsafe-inline'` or per-build script hashes. requirements.md also lists a `web` service. |
| Job queue in Postgres instead of Redis | The stack fixes RQ or Arq on Redis. Making Postgres the record of due work (M9) already removes the risk. |
| Redis persistence (AOF or RDB) to keep schedules | It makes Redis a second source of truth that also needs backing up. Postgres-driven jobs that can safely run twice make losing Redis harmless. |
| Arq, the A19 fallback | Its jobs are async while the services are sync; blocking calls would stall its event loop. With `job_runs` in Postgres, the queue library no longer affects correctness. (zoom-out preferred Arq `cron_jobs` with `asyncio.to_thread`; the other lenses outweighed it.) |
| Separate `rq-scheduler` or `rq cron` service | It works but adds a process to watch. Kept as the fallback if the in-worker ticker fails in Phase 0. |
| Whole database on the `C` locale | `pg_trgm` then drops Devanagari. `COLLATE "C"` on `rank` alone fixes ordering. |
| ICU collation for the database | ICU upgrades also invalidate indexes, and it doesn't make base-62 ranks sort in byte order. |
| Integer board positions with renumbering | One move rewrites many rows, each adding history noise and version bumps. |
| Meilisearch, Typesense or OpenSearch | 200 MB–1 GB of RAM, outside the fixed stack, and a second index to sync, back up and permission-filter. |
| Nepali Hunspell dictionary or a C parser extension | No maintained Nepali dictionary exists, and an extension needs a custom Postgres image. |
| Transliteration at query time for cross-script search | Latin to Devanagari is ambiguous. A key computed when text is saved is deterministic. |
| WebSockets or Server-Sent Events for the board | Excluded by section 5. Polling every 20 s with ETags is about 2 requests per second at 30 users. |
| Edit locks, CRDT merging, or last write wins | Locks need heartbeats and leave stale locks. CRDT needs WebSockets. Last write wins loses the first save without telling anyone. |
| Serving images inline, or from a separate attachment domain | Inline serving breaks the owner's `Content-Disposition` rule. A second domain is impossible on IP-only installs. Neither is needed, since `<img>` ignores the header. |
| Server-side thumbnails (Pillow or libvips) | Decoding untrusted images risks decompression bombs and CPU spikes on 2 vCPU. Deferred past the MVP. |
| Attachments stored in Postgres | Dumps grow with every file and hit the 2 GiB asset limit within months. requirements.md also fixes a Docker volume. |
| WAL archiving or point-in-time recovery (wal-g, pgBackRest) | GitHub releases can't hold thousands of WAL segments. A 24 h recovery point is accepted. |
| restic, borg or kopia | None of them writes to GitHub releases, which the owner fixed as the target. |
| Git LFS for backups | LFS objects can't be deleted short of deleting the repo, and quotas apply. |
| Private key on the VM or in Actions secrets, or a symmetric passphrase in `.env` | Each lets the VM or CI decrypt every backup. |
| Postgres row-level security as a second permission layer | The actor would have to be set on every pooled connection and in the worker, and a missed one fails without any error. Composite foreign keys plus registry-driven tests cover the risk. |
| Prometheus, Grafana, Loki, Sentry, OpenTelemetry | 150 MB to more than 1 GB of RAM each; Sentry SaaS breaks the no-SaaS rule. A single admin needs alerts and one status page, not dashboards. |
| Uptime Kuma on the VM, or healthchecks.io | Uptime Kuma can't detect the loss of the VM it runs on; healthchecks.io is SaaS. The GitHub Actions release-age check covers that case. |
| Autoheal container, or docker.sock mounted in the API | docker.sock gives root on the host. Restart policies plus processes that exit on fatal errors give the same recovery. |
| pg_cron | Not in the official image, and the jobs still need Python for SMTP. |
| PgBouncer | Sized connection pools fix the same problem without another service. |
| `alembic downgrade` for rollback | Data-changing down-migrations lose information and are rarely tested. Additive releases are safer. |
| Running migrations when `api` starts | The two uvicorn workers would race, and a failed migration becomes a restart loop. |
| Old and new `api` side by side during upgrades | Not enough memory on 4 GB. A 1–2 minute outage is acceptable for 30 users. |
| Turning off HSTS in internal-CA mode, or plain HTTP internally | The first teaches users to click through certificate warnings. The second breaks the `__Host-` Secure cookie. Backing up the CA fixes the cause. |
| Counting polling as activity, or a longer idle limit | Breaks the owner's 30-minute rule. |
| Server-side drafts table | It would make typing count as activity and keep text off shared browsers. The activity ping plus browser drafts keyed by user cover the same cases with no new table. Revisit if shared computers are common. |
| Templates as per-project data editable by admins (inventive-catalyst) | Needs a table, a form and validation before anyone knows the three templates are insufficient. Measure with `template_key` during the pilot first. |
| Per-user "simple mode" | Two UIs double the test surface. Fields chosen by the template give the same effect with one UI. |
| 403 with a "Request access" button for non-members | Reveals that the issue exists. A neutral 404 message gives the same guidance. |
| Stored `*_html` columns with a `render_version` and re-render migrations (implementation-readiness) | Every renderer or sanitiser change needs a backfill, and stored mention names go stale. Rendering one issue's description and comments on read takes well under a millisecond each, with a cache. |
| Building `issue_events` as the source of issue state (event sourcing) | It doubles the write path and turns every schema change into a replay problem. |
| Self-hosted product analytics | Another service on a 4 GB VM, against the no-telemetry intent. The signals needed are already in the database. |
| One uvicorn process to save about 125 MB | The memory budget has room, and a second process keeps the API answering during argon2 hashing or a crash. |
| Signed stateless session cookies | The 30-minute idle limit and instant revocation on deactivation need server-side state. |

## Key Decisions & Staging for Next Steps

### Decisions taken in this brief

The owner can override any of these.

* **D1.** Postgres is the only system of record. Redis holds nothing needed for correctness, and Redis, search vectors and rendered HTML can all be rebuilt from Postgres. (M9, M10, M20)
* **D2.** Keep RQ and drop the Arq fallback. An in-worker ticker queues the sweep every 60 s, and jobs are made idempotent through `job_runs`. (M9)
* **D3.** `rank` uses `COLLATE "C"` with a deferrable unique constraint and the project row lock. The database locale is set explicitly in Phase 0, after the Devanagari smoke tests. (B1, B2)
* **D4.** Project scoping is enforced by composite foreign keys plus one action registry that generates the route-walk and permission-matrix tests. (B4)
* **D5.** Body size limits are enforced in Caddy and in pre-body middleware, and uploads stream to disk. (B3)
* **D6.** Backups:
  * the backup image is built `FROM` the pinned `postgres:16` image;
  * every backup is verified before retention runs;
  * attachments are archived nightly (new files only) with a manifest;
  * Caddy's `pki` directory and `.env` go in the backup set;
  * an inbox repo and a vault repo separate writing from retention;
  * there is one `age` recipient per key holder plus an offline key.

  (B5, B6, M2, M3, M4)
* **D7.** Upgrades use `upgrade.sh`, a deploy bundle, additive-only migrations, and roll forward only. (B7)
* **D8.** Three database roles plus an `audit_events` table. (M11)
* **D9.** Field-level PATCH. Rank, status and other single-value fields never conflict with text edits. (M13)
* **D10.** Activity is counted from unsafe requests and an explicit activity ping. Deadlines come from the server. A write that hits an expired session is replayed after re-authentication. (M12)
* **D11.** Search runs as one SQL query with a single ranking expression and NFC normalisation, and matches within the same script by default. (M14)
* **D12.** Images display through plain `<img>` tags on the attachment endpoint, provided the Phase 3 browser test passes. Uploads are staged before the issue exists. (M15)
* **D13.** Markdown is the stored source and is rendered on read. History records facts, not content. (M20)
* **D14.** Team = project. A "Planwise feedback" project is seeded at install, and `user_activity_days` starts in Phase 1. (M1)

### Decisions the owner must make

| # | Decision | Needed before | Default if no answer |
|---|---|---|---|
| O1 | Each team's 3–5 use cases, the numeric targets, and the review dates | Phase 2 | Phase 2 proceeds, and success can't be judged |
| O2 | Is cross-script search (`kaam` → `काम`) in scope? | Phase 4 | Non-goal |
| O3 | Nightly incremental attachment backup, or accept the 7-day window | Phase 0 | Nightly incremental (recommended) |
| O4 | Name the two key holders (Q9), confirm the author name (Q1), and create a GitHub machine account | Phase 0 | Blocks the backup setup |
| O5 | Requesters join as Members, or a new "reporter" role is added | Phase 1 | Members |
| O6 | Allow MP4 (download only), and confirm HEIC is handled by conversion | Phase 3 | MP4 not allowed |
| O7 | Which Redis licence counts as "fully free" (7.2.x BSD or 8.x AGPLv3) | Phase 0 | Latest 7.2.x |
| O8 | One pilot team after Phase 5 | Phase 5 | No pilot; first real use after Phase 7 |
| O9 | Is Let's Encrypt (an outside service contacted at runtime) allowed in public-DNS mode? | Phase 0 | Internal CA or company certificate only |
| O10 | Are shared computers common enough to need server-side drafts? | Phase 2 | Browser drafts keyed by user |

### Staging

| Stage | Work | Findings |
|---|---|---|
| Revise architecture.md (before Phase 0) | Settle the 7 Blockers in the design. Add context, goals and non-goals, the traceability table, endpoint inventory, risk register, cost, the per-phase scope and exit-check table, a glossary, and an open-items list. Get answers to O1, O3, O4, O7 and O9. | B1–B7, M24, M25, N4–N6 |
| Phase 0 | Initdb locale and the Devanagari and rank smoke tests. Compose start order, restart policies, memory limits and log caps. Caddy body limits. Three database roles. Backup image from `postgres:16`, with verification, manifest, nightly incremental archives, the inbox/vault repos and `restore.sh`. Upgrade, preflight and deploy bundle. RQ ticker, `job_runs`, status endpoint skeleton and the off-VM release-age check. Compose 2.7 check in CI, `.gitattributes`, and memory measured in CI. GHCR token check. | B2, B3, B5–B7, M2–M9, M11, M26, N7, N9, N10 |
| Phase 1 | Policy action registry and composite-key pattern. `user_activity_days`. Error catalogue. Session rules (activity ping, server deadlines, re-auth and replay). Login limits with trusted forwarded IPs. `audit_events`. Seeded feedback project. | B4, M1, M11, M12, M17, M18 |
| Phase 2 | Event list and versioned JSONB formats. Field-level PATCH. `notifications` table and `notify()`. Create flow, editor and `template_key`. Composite foreign keys on issues. Render on read. | B4, M13, M19, M20, M21, N1–N3 |
| Phase 3 | Rank implementation. `<img>` display test in three browsers. Staged uploads. OOXML and ODF detection. Mobile drag, "Move to…" and the HEIC check. Board ETag and Done window. | B1, M15, M16, M22 |
| Phase 4 | Single-query search, normalisation, team sample set, cross-script decision (O2). | M14 |
| Phase 5, then pilot | Email outbox states, recipient rules, permission checks at read and send, SMTP health. One team starts real use after a restore from GitHub has been tested. | M9, M10, M19, O8 |
| Phase 6 | Sprint state rules and switch helper. Adoption panel. Streamed CSV export. | M1, M8, M23 |
| Phase 7 | Load test of 30 users with a backup running. Restore onto a fresh VM by someone other than the author. `docs/ops.md` with one section per status check, plus restore, rollback and the quarterly drill. | M3, M5, M8, M24 |

### Owner resolutions (2026-12-01)

The owner accepted every recommendation and default, plus these changes proposed after the review:

* **O2:** cross-script search is a non-goal.
* **O3:** attachments are backed up nightly (new files only), so the database and files restore to the same night.
* **O5:** requesters join as Members.
* **O6:** MP4 is not allowed.
* **O7:** Valkey (BSD licence) replaces Redis.
* **O9:** Let's Encrypt is allowed as an opt-in mode.
* **Deferred to Phase 7:** the inbox/vault backup repos (M3).
* **Status page (M5):** cut to five checks: backups, worker, disk, email, TLS.
* **Logging (M6):** the client-error endpoint and CSP report collection are cut.
* **Sessions (M12):** the cross-tab timer is replaced by each tab asking the server for its deadlines before showing a warning.

Still open: O1 (before Phase 2), O4 (before the first production install), O8 (by the end of Phase 5), O10 (default: drafts kept in the browser).

### Next step

`docs/architecture.md` version 2 now includes all of the above. Phase 0 is in progress.
