# Running Planwise for 100–200 people

Planwise ships sized for 20–30 people on a 2 vCPU / 4 GB VM (architecture.md 3.1). This guide says what to change when 100–200 people use it at the same time, what to watch, and how to check a VM with the load test. It applies to both API builds (.NET and Python); where they differ, the text says so.

Short version:

* The steady work of 100–200 people is light: about 0.3 requests per second per person, most of them cheap. The stack's defaults are too small in three places: the VM, the number of API processes (Python build) or the size of the connection pool (.NET build), and the memory and connections Postgres gets. All of them are settings in `.env`.
* The weak spot is many people signing in at the same moment, not the work after it. See [Sign-in at 9:00](#sign-in-at-900).
* One VM without a standby is still reasonable for an internal tool at this size, if backups run more often than nightly and a restore has been practised. See [One VM, no standby](#one-vm-no-standby).

## Measured results

<!-- FINAL-NUMBERS:BEGIN  (placeholder: replace this block with the table from the final measurement run) -->

> **Placeholder.** The final numbers are not in yet. Every `TBD` below is filled from the final run on the release code (results.md, sections "Response times" and "Resources").

| API build | People | Requests/s | API p50 ms | API p95 ms | API p99 ms | Errors | Sign-in p95 ms | API CPU (cores) | API memory MB | Database connections (peak) | Database CPU (cores) | Holds |
|---|---|---|---|---|---|---|---|---|---|---|---|---|
| .NET | 30 | TBD | TBD | TBD | TBD | TBD | TBD | TBD | TBD | TBD | TBD | TBD |
| .NET | 100 | TBD | TBD | TBD | TBD | TBD | TBD | TBD | TBD | TBD | TBD | TBD |
| .NET | 200 | TBD | TBD | TBD | TBD | TBD | TBD | TBD | TBD | TBD | TBD | TBD |
| Python | 30 | TBD | TBD | TBD | TBD | TBD | TBD | TBD | TBD | TBD | TBD | TBD |
| Python | 100 | TBD | TBD | TBD | TBD | TBD | TBD | TBD | TBD | TBD | TBD | TBD |
| Python | 200 | TBD | TBD | TBD | TBD | TBD | TBD | TBD | TBD | TBD | TBD | TBD |

Highest number of people that still holds: .NET **TBD**, Python **TBD**. What gives way first: **TBD**.

<!-- FINAL-NUMBERS:END -->

The test data behind these numbers: about 360 accounts, 52 projects, 50,000 issues (20,000 of them help desk tickets), 200,000 comments, 300,000 history entries and 300,000 time logs. That is a database of about 630 MB.

## Recommended settings

These come from reading the code and the Compose file and from short trial runs. Confirm them against the table above once it is filled.

Every row with a name in capitals is a line in `.env` (the Sizing block of `.env.example`; `scripts/upgrade.sh` adds lines that an older `.env` does not have). Change the value and run `docker compose up -d --wait`.

| Setting | Shipped (20–30 people) | 100 people | 200 people |
|---|---|---|---|
| VM | 2 vCPU, 4 GB, 2 GB swap | 4 vCPU, 8 GB, 2 GB swap | 4 vCPU, 8 GB, 2 GB swap |
| Disk | 20 GB+ | 100 GB+ | 200 GB+ (see [Disk](#disk)) |
| `POSTGRES_MEM_LIMIT` | 1g | 2g | 2g |
| `POSTGRES_SHARED_BUFFERS` | 256MB | 512MB | 1GB |
| `POSTGRES_EFFECTIVE_CACHE_SIZE` | 4GB (the Postgres default) | 2GB | 2GB |
| `POSTGRES_MAX_CONNECTIONS` | 40 | 60 | 60 |
| Postgres `work_mem` (fixed in the Compose file) | 8MB | 8MB | 8MB |
| Postgres `shm_size` (override file, below) | Docker default (64 MB) | 256m | 256m |
| `API_MEM_LIMIT` | 2560m | 2560m | 2560m |
| `API_WORKERS`, Python build only | 2 | 2 | 4 |
| `DB_POOL_SIZE` + `DB_MAX_OVERFLOW`, Python build (for each API process) | 5 + 2 | 5 + 2 | 5 + 2 |
| `DB_POOL_SIZE`, .NET build (the whole pool) | 10 | 24 | 32 |
| Worker, web, Caddy, Valkey | as shipped | as shipped | web 512m, Caddy 256m (override file, below) |

Why these:

* **Python API processes.** One Python process uses at most one CPU core for request handling. Two processes are enough for 100 people. At 200 people two processes leave little room for peaks: one slow report keeps a process's core busy for seconds. Four processes need a VM with four cores.
* **Connections.** Every request holds one database connection from start to finish. In steady work only a few are busy at once, even at 200 people. On the Python build the pool of a process fills when its requests wait for the processor, not for the database, so more processes help and a bigger pool does not; leave the pool at 5 + 2. On the .NET build the pool runs out when many people sign in together (see [Sign-in at 9:00](#sign-in-at-900)), and a bigger pool gives that queue room. What has to fit in `POSTGRES_MAX_CONNECTIONS` is worked out under [Database connections](#database-connections).
* **API memory.** See [API memory](#api-memory). The shipped limit already fits four processes, so it is the same in all three columns.
* **Postgres memory.** The test database of 630 MB no longer fits in 256 MB of `shared_buffers`. `POSTGRES_EFFECTIVE_CACHE_SIZE` tells the query planner how much of the database is likely to be in memory. The container's limit covers the file cache too, so a value above `POSTGRES_MEM_LIMIT` promises the planner memory that Postgres cannot have. The shipped 4GB is the Postgres default, left as it was. A database of several GB wants more than this table gives: a 16 GB VM with a limit of 4g and a cache size of 6GB (not measured).
* **`shm_size`.** A precaution. Postgres uses shared memory when it runs a large query on several cores, and Docker gives a container only 64 MB of it. When that runs out, the query fails with "could not resize shared memory segment".

For 200 people on the Python build, `.env` has these lines (the others stay as shipped):

```
API_WORKERS=4
POSTGRES_MAX_CONNECTIONS=60
POSTGRES_SHARED_BUFFERS=1GB
POSTGRES_EFFECTIVE_CACHE_SIZE=2GB
POSTGRES_MEM_LIMIT=2g
```

The three values that are not in `.env` go in an override file, so that upgrades do not overwrite them. Save this as `compose.scale.yml` next to `docker-compose.yml`:

```yaml
services:
  postgres:
    shm_size: 256m
  web:
    mem_limit: 512m
  caddy:
    mem_limit: 256m
```

Then add `COMPOSE_FILE=docker-compose.yml:compose.scale.yml` to `.env` (so every `docker compose` command and script uses both files) and run `docker compose up -d --wait`. `docker compose config` shows the merged result.

### Database connections

Postgres refuses a connection once `POSTGRES_MAX_CONNECTIONS` are open, and keeps 3 of them for its superuser (for you, with `psql`, when something is wrong). What Planwise can open at the same moment:

| Who | Connections |
|---|---|
| API, Python build | `API_WORKERS` × (`DB_POOL_SIZE` + `DB_MAX_OVERFLOW`) |
| API, .NET build | `DB_POOL_SIZE` |
| Worker | 3 |
| A migration run (every start and upgrade) | 2 |
| The nightly backup | 2 |

So the rule is: **API connections + 7 ≤ `POSTGRES_MAX_CONNECTIONS` − 3.**

| Python build | API | + 7 | + 3 kept back | `POSTGRES_MAX_CONNECTIONS` | Free |
|---|---|---|---|---|---|
| Shipped: 2 processes, 5 + 2 | 2 × 7 = 14 | 21 | 24 | 40 | 16 |
| 4 processes, 5 + 2, nothing else changed | 4 × 7 = 28 | 35 | 38 | 40 | 2 |
| 200 people: 4 processes, 5 + 2 | 4 × 7 = 28 | 35 | 38 | 60 | 22 |
| The largest pool that fits in 60: 4 processes, 8 + 4 | 4 × 12 = 48 | 55 | 58 | 60 | 2 |

For the .NET build: shipped 10 + 7 + 3 = 20 of 40; at 200 people 32 + 7 + 3 = 42 of 60.

Four processes fit in the shipped 40 connections with two to spare. Raise the limit to 60 all the same: a connection costs Postgres a few MB only while it is open, and the spare ones are what a second `psql` window or a larger pool later needs.

The Python build checks this sum each time the stack starts. The `migrate` service, which runs before the API and the worker, reads `max_connections` from the database and stops with a message that shows the sum when the settings do not fit; `docker compose up` then fails, and `docker compose logs migrate` shows the message. Nothing is changed in the database before the check. The two pool settings are limited to 20 each, and `API_WORKERS` to 32.

### API memory

The API container's limit is a ceiling. The Python build's processes are killed and restarted when the container goes over it, which drops the requests they were answering; the .NET build adapts to the limit by collecting garbage more often, which costs CPU. So the limit has to be above the busiest moment, and memory that is not used stays free for the rest of the VM.

* In trial runs with 100 people and the test data, measured without a container limit, the API used 800–950 MB (.NET) and 765–1,130 MB (Python, two processes). With 30 people the Python build used 510–620 MB.
* For the Python build that is at most 1,130 / 2 = 565 MB for a process that serves 50 people.
* 200 people on four processes are again 50 people for each process: 4 × 565 MB = 2,260 MB. This is worked out from the 100-people runs, not measured.
* The shipped `API_MEM_LIMIT=2560m` is that plus 300 MB (13 %).
* Two short runs with 200 people on four processes used at most 1,150 and 1,210 MB. They ran on a small database (the demo data), where the reports are cheap, so they show that the limit has room, not how much real data needs.

On the shipped 4 GB VM the limits of all containers now add up to about 5.0 GB, which is more than the VM has. That is safe as long as two API processes run there (they stay under 1.2 GB), and the 30-person load test checks that all containers together use less than 2.2 GB. If you prefer limits that add up to less than the VM's memory, set `API_MEM_LIMIT=1280m` on a 4 GB VM; do not run four processes with it. On the 8 GB VM for 200 people the limits add up to 6.2 GB (Postgres 2g, API 2560m, worker 384m, web 512m, Valkey 96m, Caddy 256m, backup 512m).

## Sign-in at 9:00

Checking a password is slow on purpose (about 0.1–0.5 s of one CPU core), and each API process checks at most two at a time. Everyone else waits in line.

* An ordinary morning, with sign-ins spread over ten minutes or more, is no problem: in a trial run, 100 people signing in over 100 seconds had no errors on either build.
* When everyone signs in within a minute (after an outage, or when all sessions end together), sign-in takes several seconds. In a trial run with 100 people signing in within 30 seconds on the shipped settings, the .NET build ran out of database connections: sign-ins and other requests failed with a server error for about 40 seconds, then everything recovered by itself. The Python build queued the sign-ins without errors.
* On the Python build a sign-in that waits for its password check holds no database connection, so a wave of sign-ins makes sign-in slow and leaves the pool to everyone else. A request that still cannot get a connection within 10 seconds is answered 503 with `Retry-After`. On the .NET build, until it has the same change, a waiting sign-in holds a connection; the larger pool in the table gives that queue more room.
* Sessions end after 8 hours, or after 30 minutes without activity. People are signed out one by one, not all at once, so a storm needs a cause such as a restore (which signs everyone out).

## Everyone behind one office address

Planwise has no limit on ordinary requests per network address, so 200 people behind one office router work normally. Limits that count per person (120 changes a minute, 5 wrong passwords per account in 15 minutes, 3 password reset emails an hour, 1 GB of uploads a day) are not affected by a shared address.

One limit counts per address, and the two builds differ here.

* **Python build:** an address is slowed down, never blocked (architecture.md 4.3). After 30 wrong passwords from one address within 15 minutes, sign-ins from that address wait 60 seconds (answer 429 with `Retry-After`), and the count starts again; each further slow-down within the hour is twice as long, up to 15 minutes. During the wait, every account that has signed in from that address in the last 30 days still signs in. So an office is not held up by one person's typing or one misconfigured script.
* **.NET build**, until it has the same rule: **30 wrong passwords from one address within 15 minutes block every sign-in from that address** (answer 429, "try again later") until the 15 minutes are over. With 200 people on one address this can happen on a morning after a password policy change, or when one misconfigured script keeps trying.

People who are already signed in keep working on both. If people at the office cannot sign in:

1. Check that it is this limit: `docker compose exec valkey valkey-cli --scan --pattern 'login:ip*'` lists the addresses. `login:ipwait:<address>` is a slow-down in force (Python build); `login:ipfail:<address>` is the count of wrong passwords (on the .NET build, the blocked address once it reaches 30).
2. Find the cause before clearing it: `docker compose logs --since 30m api | grep "sign-in failed"` shows how many attempts failed and when.
3. Clear it: `docker compose exec valkey valkey-cli del 'login:ipfail:<address>' 'login:ipwait:<address>' 'login:ipstrikes:<address>'`.

## Disk

* **Database:** about 630 MB for the test data above; plan about 13 KB per issue with its comments, history and time logs. 200 people creating 200 issues a working day add roughly 0.7 GB a year.
* **Attachments:** about 15 GB a year at 30 people (ops.md). Plan 50 GB a year at 100 people and 100 GB a year at 200.
* **Backups on the VM:** the last two backups stay in the `backups` volume, and a backup needs free space for one dump plus a scratch copy of the database while it runs. Plan twice the database size plus the attachment archives of two months.
* Uploads stop when less than 5 GB or 10 % of the disk is free. On a 200 GB disk that is 20 GB, so plan the disk with that margin.

## Backups at this size

The nightly backup uploads to a private GitHub repository as release files of up to 1.9 GB each, with a full copy of all attachments once a month. That design fits 15 GB of attachments. At 50–100 GB a year the monthly full copy takes hours and hundreds of release files. Before going past about 20 GB of attachments, move the off-site copy to storage made for it (object storage, or disk snapshots from the VM provider) and keep the GitHub upload for the database only. This needs a change to the backup container; it is not a setting.

## One VM, no standby

With 200 people the cost of an outage is higher, and the shipped design has two limits:

* **Up to 24 hours of work can be lost** (the backup runs once a night).
* **A dead VM means hours of downtime**: install on a new VM, download and restore the backup. With 100 GB of attachments the restore alone takes hours. Help desk response times (SLAs) keep running during the outage.

What to change, in this order:

1. Turn on daily disk snapshots at the VM provider, and keep the attachments on a volume that can be snapshotted. This is cheap and cuts the restore time to minutes.
2. Add an external check on `https://<your domain>/api/v1/health` that alerts a person. Planwise cannot report its own outage.
3. Run the database backup more often than nightly, or archive the Postgres write-ahead log, so that at most minutes of work are lost. This needs a change to the backup container.
4. Only when an hour of downtime is not acceptable (for example a help desk with contractual response times): add a second VM with a Postgres streaming replica and a copy of the attachments. This is a different deployment, not a setting.

Practise the restore drill (ops.md, Backups) every quarter on a VM of the real size, and write down how long it takes.

## What to watch

* **Admin → Status**: disk, backup age, worker.
* **Memory:** `docker stats --no-stream`. A container that stays near its limit, or an API or Postgres container that restarted (`docker compose ps`), needs a higher limit.
* **Database connections:** `docker compose exec postgres psql -U postgres -d planwise -c "select state, count(*) from pg_stat_activity where datname = 'planwise' group by 1"`. Many connections in `idle in transaction` for seconds mean requests are queuing.
* **Slow statements:** Postgres logs every statement over 500 ms: `docker compose logs postgres | grep duration`. The usual ones are search and the help desk reports.
* **Errors:** `docker compose logs api | grep -i "pool"` shows whether the API ran out of database connections.

## Checking a VM with the load test

`scripts/load-test.sh` drives the stack through Caddy the way people use it: sign-in, home, My Work, boards, lists, issues with comments and history, search, notifications, creating and editing issues, moving cards, comments, time logs, and the background polling of the web app. One person in five works in the help desk (agents, requesters, managers) when a service desk project exists.

Each step sends the requests the web app sends for that page, with the same parameters. The managers' three steps are the tabs of the Support page:

| Step | Requests |
|---|---|
| `support_overview` | `GET /support/overview`, for every ticket or with `from` and `to`; now and then one client's open tickets, `GET /support/desks` and `GET /support/client-tickets?client_id=` |
| `sla_report` | `GET /support/desks` and `GET /clients` for the filters, then `GET /support/sla-report` with `limit=100` and, as the page opens, `from` 30 days back; now and then a level, client, desk or other dates, and "Show more" (`limit=200`, up to 500) |
| `time_report` | `GET /clients` (and `GET /admin/users` for an admin) for the filters, then `GET /support/time-report?from=&to=&include_rows=false` for the current week, an earlier week, or a month or quarter |

Until this was corrected, `time_report` asked for `GET /reports/time` (the Reports area's time by person, another report) and `sla_report` sent no `limit`, which asks for 500 rows instead of the page's 100. Numbers for these two steps from runs before the correction do not compare with later ones.

Run it on a test VM of the planned size, never on the live one: it needs `PLANWISE_ENV=development` and `PLANWISE_DOMAIN=planwise.test`, creates test accounts and writes test data. An empty database gives flattering numbers, so restore a recent backup first. The test people then work in their own test project, but lists, search and reports run against tables of the real size.

```
# Quick check (the default): 30 people for one minute at a fast pace
scripts/load-test.sh

# Capacity check: 200 people at a realistic pace for five minutes after a 30 second sign-in storm
LOAD_USERS=200 LOAD_SECONDS=330 LOAD_THINK=20 LOAD_RAMP=30 LOAD_MEMORY_LIMIT_MB=12800 scripts/load-test.sh
```

| Setting | Meaning | Quick check | Capacity check |
|---|---|---|---|
| `LOAD_USERS` | people | 30 | 100, 200, ... |
| `LOAD_SECONDS` | length of the run | 60 | 330 or more |
| `LOAD_THINK` | average pause between two actions of one person, in seconds | 4 | 20 |
| `LOAD_RAMP` | everyone signs in within this many seconds (at most half the run) | 20 | 30 (worst case) to 300 (ordinary morning, with a run of 600 or more) |
| `LOAD_SUPPORT_SHARE` | share of people in help desk roles | 0.2 | 0.2 |
| `LOAD_MEMORY_LIMIT_MB` | all containers together must stay under this | 2200 | about 80 % of the VM's memory |

The script prints one line per kind of request (count, errors, p50, p95, p99), then a summary, and writes the same as JSON to `/tmp/planwise-load/summary.json`. How to read it:

* `sign-in`: how many people got in and how long it took. More than a few seconds means the sign-in queue is the limit.
* `sign-in storm ... steady work after it ...`: errors while everyone signed in, and response times once everyone was in. Judge the two separately.
* `by status`: `429` is a rate limit, `5xx` is a server error, `no answer` is a lost request. None of them should appear.
* `RESULT: pass` needs all of: everyone signed in, 95 % of sign-ins under 5 seconds, no 429, 5xx or lost request, at most 1 % other errors, and a p95 under 2 seconds for every kind of request.

All test people come from the address of the machine that runs the script, so the run also covers the shared-office-address case.
