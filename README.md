# Planwise

Planwise is a self-hosted work tracker for small teams (20–30 people), built to replace Jira. It runs as one Docker Compose stack on a single 2 vCPU / 4 GB VM. By default it uses no outside services at runtime: no SaaS, no CDNs, no telemetry. One optional feature, Meetings and AI, sends meeting recordings and text to services an admin chooses; it is off until an admin enters keys ([`docs/meetings.md`](docs/meetings.md)).

**Status:** all planned phases (0 to 7) are built: sign-in and invites, roles and projects, issues with templates and history, a drag-and-drop board, comments and mentions, attachments, search and saved filters, My Work, calendar, notifications with optional email, sprints, dashboards, printable reports (project status, time by person, all projects), CSV export, admin screens, and verified encrypted backups. Added since: optional meeting recording with AI-written minutes and proposed tasks, AI drafts for task descriptions and sub-tasks, and a help desk (a ticketing portal, service desks with SLA targets, clients, support levels and support reports). The backend is ASP.NET Core (.NET 10) with EF Core on PostgreSQL. The operations guide is [`docs/ops.md`](docs/ops.md).

* What the owner asked for: [`docs/requirements.md`](docs/requirements.md)
* How it is built and why: [`docs/architecture.md`](docs/architecture.md)
* Design review findings: [`concepts_brief.md`](concepts_brief.md)
* The help desk (service desk, ticket portal, SLAs): [`docs/ticketing.md`](docs/ticketing.md)
* Running it day to day (install, email, backups, restore, upgrades, problems): [`docs/ops.md`](docs/ops.md)
* Meetings and AI, the optional feature that uses outside services: [`docs/meetings.md`](docs/meetings.md)

## Using Planwise (for everyone)

* **Your home page is My work:** what is overdue, due this week, assigned to you, and what you asked others for.
* **Create** (top right, or press `c`) starts from a template: Request, Bug, Content task or Blank. Only the title is needed; more fields are under *More details*. What you type is kept as a draft if you close the page or get signed out.
* **Board:** drag cards between columns (on a phone, press and hold first, or use *Move to…* on the card).
* **Mention someone** by typing `@` in a description or comment. They get a notification under the bell (and an email, if they chose that in *Your settings*).
* **Attach files** by pasting or dropping them into the editor, or with *Attach files*. Up to 25 MB: images, PDF, text, CSV, Word, Excel, PowerPoint, OpenDocument.
* **Find things** with the search box: words in English or Nepali (either script), or an item key like `MKT-42` to jump straight to it. Save searches you use often.
* **View only** members can read everything but not change anything. Ask a project admin if you need more.

## The help desk (ticketing portal)

* **Any project can be a service desk.** A project admin turns it on under *Project settings → Service desk*, writes a short intro and adds request types (for example *Laptop problem* or *Access request*), each with a default priority, an optional default assignee and SLA targets in hours for the first response and for resolution.
* **Everyone in the company can raise a ticket** at `/portal`. Staff use their normal account. People who only need help get a **requester** account (Admin → People → invite, account type *Requester*, or `dotnet Planwise.Api.dll cli create-user EMAIL NAME --requester`): they see only the portal and their own tickets.
* **Agents work tickets as normal issues** on the board, and in the project's **Queue** (`/p/<KEY>/queue`), sorted by the nearest SLA deadline, with views for unassigned, mine, breached, waiting on the requester and resolved.
* **Replies or internal notes:** an agent's comment on a ticket is a public reply unless they switch it to *Internal*. Requesters never see internal notes.
* The requester is notified when an agent replies or the ticket's status changes. A requester reply reopens a resolved ticket. Requesters can mark a ticket resolved and rate it from 1 to 5. Every hour the worker tells the assignee (or the desk admins) about tickets that have missed an SLA target.
* **Clients:** admins keep a list of the companies the team supports (Admin → Clients) and link requesters, invites and projects to them. A new ticket takes the requester's client, else the desk project's; agents can change it on the ticket.
* **Levels and escalation:** each ticket is L1, L2 or L3 (from its request type, changeable by agents). A desk can set SLA hours per level, which win over the request type's hours, and name escalation contacts who are also told when a ticket misses a target.
* **Support reports** (`/support`): an overview of open, closed and breached tickets by client, level, status and desk; an SLA report of every target that was missed or is overdue; and a time report of hours per person and day, split into support (tickets) and implementation (other project work) by client. See [`docs/support-operations.md`](docs/support-operations.md).

The full description, including the API, is in [`docs/ticketing.md`](docs/ticketing.md).

## What runs

| Service | What it does |
|---|---|
| `caddy` | HTTPS, security headers, request size limits, the "restarting" page |
| `web` | Next.js pages (no data access; the browser calls the API) |
| `api` | ASP.NET Core REST API under `/api/v1` (the same image runs `migrate` and `worker`) |
| `worker` | Background jobs: email, daily digest, due-soon reminders, status alerts, clean-up; a tick every 60 s |
| `migrate` | Runs database migrations, then exits |
| `postgres` | PostgreSQL 16, the only system of record |
| `valkey` | Job wake-ups and rate-limit counters; holds nothing that must survive a restart |
| `backup` | Nightly verified, encrypted backups (local and GitHub) |

## Requirements

* A Linux VM, amd64, with 2 vCPU, 4 GB RAM, a 2 GB swap file, and at least 20 GB of disk
* Docker Engine 20.10.10 or newer, with Docker Compose 2.7 or newer
* Ports 80 and 443 reachable by your users

Run `scripts/preflight.sh` to check a machine.

## Development

You need Docker and bash (on Windows, use Git Bash). Nothing else needs to be installed on your machine.

```bash
scripts/init-env.sh          # creates .env with random passwords (never commit it)
docker compose -f docker-compose.yml -f compose.dev.yml build
scripts/dev-backup-key.sh    # development-only backup key in ./dev-backup.agekey

export COMPOSE_FILE="docker-compose.yml:compose.dev.yml"   # Git Bash on Windows: use ";" instead of ":"
docker compose up -d --wait
```

Create an admin with `docker compose exec api dotnet Planwise.Api.dll cli invite-admin you@example.com` and open the printed link, or load demo data with `docker compose exec api dotnet Planwise.Api.dll cli seed-demo` (sign in as `demo-admin@example.com`, or as the portal-only `demo-requester@example.com`; the password is `demo password 1`). Open https://localhost and accept the development certificate. If ports 80 or 443 are already in use, set `PLANWISE_HTTP_PORT=8080` and `PLANWISE_HTTPS_PORT=8443` before `docker compose up`, then open https://localhost:8443.

**Tests**

| What | Command |
|---|---|
| API tests (xUnit) | `docker compose --profile test run --rm api-test`, or with the .NET 10 SDK: `cd api && dotnet test` (needs the dev Postgres and Valkey on ports 55432 and 56379, and `ffmpeg` on the `PATH` or named in `IMAGEIO_FFMPEG_EXE` for the meetings tests) |
| Web lint, typecheck, build | `cd web && npm ci && npm run lint && npm run typecheck && npm run build` |
| End-to-end (Playwright) | Start the stack with `PLANWISE_DOMAIN=planwise.test`, then run `scripts/e2e.sh` |
| Backup and restore round trip | `scripts/test-backup-roundtrip.sh` |
| Memory budget | `scripts/check-memory.sh 2200` |

The web `package-lock.json` must be generated on Linux, for example inside `node:24` with Docker. A lockfile made on Windows can leave out the Linux build packages.

**CI** (GitHub Actions):

* **Every push:** API build with analyzer warnings as errors, xUnit tests, a NuGet vulnerability audit; web lint, typecheck, build, `npm audit`; shellcheck; backup retention tests; a compose file check with Docker Compose 2.7.0.
* **Pull requests:** additionally build the full stack and run the end-to-end tests, the backup round trip and the memory check.
* **Version tags** (`v1.2.3`): publish the images to GHCR and attach a deploy bundle to a GitHub release.

## Install on a VM (summary; the full guide is in [`docs/ops.md`](docs/ops.md#install-on-a-new-vm))

1. Download `planwise-deploy-<version>.tar.gz` from the GitHub release and unpack it.
2. Run `scripts/init-env.sh`, then edit `.env`:
   * `PLANWISE_DOMAIN`: the name people type in the browser.
   * `CADDY_TLS`: how Planwise gets its HTTPS certificate:
     * an email address, for Let's Encrypt (needs a public DNS name);
     * `internal`, for Planwise's own certificate authority (devices then trust it once at `http://<host>/trust`);
     * the paths of a certificate your company gives you, placed in `./certs`;
     * `off`, for plain HTTP with no certificate (set `PLANWISE_HTTP_PORT`, e.g. `5081`, and open `http://<host>:5081`). Only on a trusted network: passwords are not encrypted, and browsers block meeting recording and "Copy link" on plain HTTP.
   * The backup settings (next section).
3. Sign Docker in to GHCR with a read-only token (`read:packages`) from a machine account: `docker login ghcr.io`.
4. Run `scripts/preflight.sh`, then `docker compose up -d --wait`.
5. Create the first admin: `docker compose exec api dotnet Planwise.Api.dll cli invite-admin you@example.com`, and open the link it prints. Then invite everyone else from Admin → People.

## Backups

**What runs:** every night at `BACKUP_TIME`, the `backup` container:

1. dumps the database;
2. **checks the dump** by restoring it into a scratch database and comparing every table's row count;
3. archives new attachments (a full archive on the 1st of each month);
4. encrypts the dump, the attachments, `.env` and Caddy's certificate authority with [age](https://age-encryption.org);
5. uploads them as a release in a private GitHub repository.

Old copies are deleted only after a newer backup has been checked. GitHub keeps 7 daily and 4 weekly backups; the VM keeps the last 2. Each run is recorded in the database (`job_runs`).

**Set up once:**

1. **Key holders.** Each key holder runs `age-keygen -o planwise-backup.key` on their own computer and keeps that file safe. They send only the public key (`age1…`). Also make one extra key for offline storage, such as in a safe. Put all the public keys in `BACKUP_AGE_RECIPIENTS`, separated by spaces. The VM never holds a private key, so the VM alone can't read the backups.
2. **Backup repo.** Create a private GitHub repo for backups and add one commit, such as a README. Create a fine-grained token, preferably from a machine account, with **Contents: read and write** on that repo only. Set `BACKUP_GITHUB_REPO` and `BACKUP_GITHUB_TOKEN`.
3. **Off-VM check.** Copy `deploy/backup/github/backup-age-check.yml` into that repo's `.github/workflows/`. It runs on GitHub, so it can still email you when the whole VM is down and no backup arrives.
4. **Vault (recommended).** Set up a second private repo with `deploy/backup/github/vault-mirror.yml`, so copies survive even if the VM is compromised (see [`docs/ops.md`](docs/ops.md#backups)).
5. **Test.** Each key holder decrypts one backup to confirm their key works.

**Restore:**

```bash
scripts/restore.sh --release backup-20261201-0200 --identity /path/to/planwise-backup.key   # from GitHub
scripts/restore.sh --local   backup-20261201-0200 --identity /path/to/planwise-backup.key   # from the VM
docker compose exec backup planwise-backup list                                             # see what exists
```

A restore:

1. replaces the database and attachments;
2. brings the schema up to the running version;
3. signs everyone out;
4. puts back Caddy's certificate authority, so browsers that already trust it keep working.

## Upgrades and rollback

1. Unpack the new release's deploy bundle over the old one. Your `.env` stays; new settings are added to it with their defaults.
2. Run `scripts/upgrade.sh <version>`.

The script:

1. checks that the last backup is under 26 hours old;
2. takes a checked safety dump;
3. runs the migrations; **if they fail, the previous version keeps running**;
4. starts the new version.

To roll back, unpack the previous bundle and run `scripts/upgrade.sh <previous-version>`. Migrations only ever add to the schema, so the older version still runs against it.

## Security notes

* **No outside contact at runtime by default:** Planwise talks only to GitHub (for backups), to SMTP if configured, and to Let's Encrypt in that TLS mode.
* **Meetings and AI (optional, off by default):** once an admin enters keys, meeting recordings go to the chosen speech-to-text service and meeting text to the chosen AI service. The keys are stored encrypted, only named people can use the feature, and recordings are never in backups. [`docs/meetings.md`](docs/meetings.md) lists exactly what is sent.
* **Secrets:** they live only in `.env`, which is backed up encrypted.
* **Containers:** every container runs as a non-root user, with all Linux capabilities dropped.
* **Database access:** the API's database user can't change the schema or truncate tables.
* **Headers:** pages get a fresh CSP nonce on every request; HSTS, `X-Frame-Options: DENY` and `nosniff` are set everywhere.
