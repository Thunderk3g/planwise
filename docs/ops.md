# Planwise operations guide

For the person who keeps Planwise running. Every command runs in the Planwise folder on the VM. The admin **Status** page (Admin → Status) links to the sections below.

## Daily: nothing

Planwise runs its own jobs: email, reminders, the daily digest, help desk SLA alerts, clean-up and the nightly backup. Global admins see a banner and a bell notification when something needs attention.

## Install on a new VM

1. Prepare a Linux VM (amd64, 2 vCPU, 4 GB RAM, 20 GB+ disk) with Docker Engine 20.10.10+ and Docker Compose 2.7+. Add a 2 GB swap file.
2. Download `planwise-deploy-<version>.tar.gz` from the GitHub release and unpack it into a folder such as `/opt/planwise`.
3. Run `scripts/init-env.sh`. It creates `.env` with random passwords and secret keys.
4. Edit `.env`:
   * `PLANWISE_DOMAIN`: the name people type in the browser.
   * `CADDY_TLS`: `internal`, an admin email (Let's Encrypt), `/certs/cert.pem /certs/key.pem`, or `off` for plain HTTP on `PLANWISE_HTTP_PORT` (trusted networks only; recording a meeting needs HTTPS, uploading a recording does not).
   * `PLANWISE_TZ`: your time zone, for example `Asia/Kathmandu`.
   * Email (optional): `SMTP_HOST`, `SMTP_PORT`, `SMTP_SECURITY`, `SMTP_USERNAME`, `SMTP_PASSWORD`, `SMTP_FROM`.
   * Backups: see [Backups](#backups).
5. Sign Docker in to GHCR with the machine account's read-only token: `docker login ghcr.io`.
6. Run `scripts/preflight.sh`, then `docker compose up -d --wait`.
7. Create the first admin and open the link it prints:
   ```
   docker compose exec api python -m app.cli invite-admin you@example.com
   ```
   This also creates the **Planwise feedback** project, where team leads file their use cases.
8. In internal-CA mode, open `http://<host>/trust` on each device once and follow the steps there.

## Backups

**How it works:** every night at `BACKUP_TIME`, the `backup` container dumps the database, restores it into a scratch database to check it, archives new attachments, encrypts everything with `age` and uploads it to a private GitHub repo. The last 2 backups also stay on the VM in the `backups` volume.

**If the Status page says the backup is late or failed:**

1. Read the log: `docker compose logs --tail 200 backup`.
2. Common causes:
   * `BACKUP_AGE_RECIPIENTS` is empty: add the key holders' public keys and run `docker compose up -d backup`.
   * The GitHub token expired: create a new fine-grained token (Contents: read and write on the backup repo only), put it in `BACKUP_GITHUB_TOKEN`, then `docker compose up -d backup`.
   * Low disk: see [Disk space](#disk-space).
3. Run a backup now: `docker compose exec backup planwise-backup run`.

**Vault copy (recommended):** the VM's token can delete releases in the backup repo, so a compromised VM could remove the off-site copies. Create a second private repo (the vault), copy `deploy/backup/github/vault-mirror.yml` into its `.github/workflows/`, and give it a read-only token for the backup repo (secret `INBOX_TOKEN`, variable `INBOX_REPO`). It copies each new backup daily, keeps 120 days, and fails (emailing the repo owner) when the newest copy is over 26 hours old. To restore from the vault, set `BACKUP_GITHUB_REPO` to the vault and `BACKUP_GITHUB_TOKEN` to a token that can read it, then run the restore.

**Restore** (replaces the database and attachments, signs everyone out):

```
scripts/restore.sh --release backup-20261201-0200 --identity /path/to/planwise-backup.key   # from GitHub
scripts/restore.sh --local   backup-20261201-0200 --identity /path/to/planwise-backup.key   # from the VM
docker compose exec backup planwise-backup list                                             # what exists
```

**Quarterly drill:** a key holder restores the newest GitHub backup onto a spare machine, signs in and opens a few items and attachments. Record the date in the feedback project.

## Worker

The worker sends email and runs the periodic jobs. The Status page warns when it hasn't run for 5 minutes.

```
docker compose logs --tail 100 worker
docker compose restart worker
```

## Email

Email is optional. Without `SMTP_HOST`, people see notifications only under the bell, and admins pass on invite and reset links themselves.

* **Set up:** fill in the `SMTP_*` settings, run `docker compose up -d`, then use **Send a test email to me** on the Status page.
* **"Email isn't sending":** the Status page shows the server's last error. Check the host, port, security mode (`starttls` for 587, `tls` for 465) and password. Messages wait and are retried after 1 minute, 5 minutes, 30 minutes, 2 hours and 12 hours, then marked failed.

## Meetings and AI (optional)

Off until an admin enters keys under **Admin, Meetings and AI**. The full guide, including what leaves the server, is [`meetings.md`](meetings.md).

* **Keys** are entered in the admin screen and stored encrypted in the database, not in `.env`. After restoring a database onto a server with a different `PLANWISE_SECRET_KEY`, enter them again.
* **Proxy:** if the server reaches the internet through a proxy, set `HTTPS_PROXY` in `.env` and run `docker compose up -d`.
* **"The connection to the service is not trusted":** the network inspects HTTPS traffic. Put its root certificate in `deploy/ca` (see the README there) and run `docker compose restart api worker`.
* **Recordings** live in the `meetings` volume and are not backed up. They are deleted 14 days after the minutes are ready (changeable in the admin screen).
* **"The minutes never arrive":** open the meeting; a failed one says why and offers Try again. If it stays on Waiting, check the worker on the Status page and `docker compose logs worker`.
* **Switching it off:** remove both keys in the admin screen. Existing minutes stay readable.

## Disk space

The Status page warns at 80 % full and is critical at 90 %. Uploads stop when less than 5 GB or 10 % is free.

* See what uses space: `docker system df` and `du -sh /var/lib/docker/volumes/*`.
* Remove old images: `docker image prune -a` (keeps images in use).
* Old local backups are removed automatically (the last 2 are kept). Safety dumps from upgrades: the last 3 are kept.
* Meeting recordings (if that feature is on): about 15 MB per hour kept, and about 115 MB per hour while a meeting is being processed.
* Growth: roughly the database plus attachments plus 2 GB, and about 15 GB a year of attachments at 30 people.

## HTTPS certificate

* **Let's Encrypt:** renewed automatically by Caddy. If the Status page warns, check that ports 80 and 443 are reachable and read `docker compose logs caddy`.
* **Internal CA:** Caddy renews its own certificates. Devices trust the root once via `/trust`. Backups include the CA so a restore keeps devices working. `PLANWISE_DOMAIN` must be exactly what people type (name or IP); a different name gets a certificate warning.
* **Plain HTTP (`CADDY_TLS=off`):** no certificate. People open `http://<host>:<PLANWISE_HTTP_PORT>`. Switching between HTTP and HTTPS signs everyone out once (the session cookie changes). The one thing the web app cannot do on plain HTTP is record a meeting in the browser; a recording can still be uploaded (meetings.md, Browsers). The **Copy** button beside a one-time link works there too; if a browser refuses, the link is selected, to be copied with Ctrl+C.
* **Your own certificate:** replace the files in `./certs` before they expire, then `docker compose restart caddy`.

## Upgrades and rollback

```
scripts/upgrade.sh 1.2.0
```

The script adds any new settings to `.env`, checks the machine and the last backup, takes a safety dump, runs the migrations (if they fail, the old version keeps running), and starts the new version. To roll back, unpack the previous release's bundle and run `scripts/upgrade.sh <previous-version>`.

## People

* **Someone forgot their password:** Admin → People → **Password reset link**, and send them the link (or they use "Forgot your password?" when email is set up).
* **Someone is locked out after 5 wrong passwords:** wait 15 minutes, or Admin → People → **Clear sign-in lock**.
* **Someone leaves:** Admin → People → **Deactivate**. They are signed out at once; their name stays in history.

## Licence

The licence is fixed in the code (`api/app/licence.py`): Planwise may be used from **1 Jan 2026** until **1 Jan 2027**, by at most **40 people**.

* **30 days before the end** the status page shows a warning and admins see a banner with the days left.
* **From 1 Jan 2027** Planwise is read-only: everyone can still sign in, see their work and export reports, but nothing can be created or changed. Sign-in, sign-out, passwords, password resets and notifications keep working. Nothing is deleted, and backups keep running. Renewing needs a new Planwise release from Wisp-tech with new dates; install it with `scripts/upgrade.sh`.
* **40 people:** active accounts and open invites together. When every place is taken, inviting someone or reactivating an account is refused. Deactivate someone who has left, or cancel an open invite (Admin → People), to free a place. Deactivated people, expired or cancelled invites, and help desk requesters (portal-only accounts) don't count. Turning a requester into a staff account needs a free place.

## Collation version changed

`migrate` refuses to run when the Postgres image's OS library changed how text sorts, because text indexes could be wrong. Fix it once:

```
docker compose run --rm --entrypoint psql postgres -h postgres -U postgres -d planwise \
  -c 'REINDEX DATABASE planwise;' -c 'ALTER DATABASE planwise REFRESH COLLATION VERSION;'
docker compose up -d --wait
```

## Demo data (development only)

```
docker compose exec api python -m app.cli seed-demo
```

Creates demo people (password `demo password 1`), project groups and teams, the Marketing and Operations projects, a flagship project part-way through its plan (`APP`, "Mobile app launch": phases, task lists, sub-tasks, links, time logs, bugs, pages, documents, custom fields and rules) and two projects built from the gallery (`WEB`, `EVT`). It also turns Operations into a help desk: three request types, three clients, tickets at different stages (answered, waiting, breached, resolved and rated), and a portal-only requester, `demo-requester@example.com`. It refuses to run when `PLANWISE_ENV=production`. Running it again adds only what is missing.

Every date in the demo is relative to the day it is seeded. To start again from an empty database on the day of a demo:

```
scripts/demo-reset.sh --yes
```

This removes the Postgres and attachments volumes of the local stack (the certificate and backups volumes are kept), rebuilds, migrates and seeds. On Windows it moves plain HTTP to port 8088 when port 80 is not set, because Windows usually keeps port 80 for itself. Sign in at https://localhost as `demo-admin@example.com`.

`scripts/web-check.sh` type-checks and lints the web app inside the build image, so no local `node_modules` is needed.
