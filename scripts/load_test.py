"""Load test: N people using the app at once, through the HTTPS front door.

Everyone signs in within the ramp-up time (the 9:00 sign-in storm). After that each person
keeps doing what people do all day, with a pause between actions (think time): home, My Work,
the board, the list with filters, opening an issue with its comments and history, search,
notifications, creating and editing issues, moving cards, commenting, logging time and the
timesheet. In the background each person polls the way the web app does (the bell every 60 s,
the open board every 20 s, My Work and the queue every 60 s, the activity ping every 60 s).

A share of the people work in the help desk instead: agents (queue, open a ticket, reply,
internal note, change status), requesters (portal list, raise a ticket, reply) and managers
(the three tabs of the Support page: overview, SLA report, time report). Every step sends the
requests the web app sends for that page, with the same parameters.

Run with scripts/load-test.sh, or directly against any stack:

    BASE_URL=https://localhost:8443 python3 scripts/load_test.py --users 100 --seconds 300

Settings (flag, or the environment variable in brackets):

    --users N            people, accounts load-01 ... load-N        [LOAD_USERS, 30]
    --seconds S          length of the run, ramp-up included       [LOAD_SECONDS, 60]
    --think S            average pause between two actions         [LOAD_THINK, 20]
    --ramp S             everyone signs in within this time        [LOAD_RAMP, 30]
    --ip-mode MODE       shared: one office address for everyone;
                         distinct: one address per person          [LOAD_IP_MODE, shared]
    --support-share F    share of people in help-desk roles        [LOAD_SUPPORT_SHARE, 0.2]
    --page-share F       share of page views that also load the
                         page itself from the web server           [LOAD_PAGE_SHARE, 0.3]
    --json FILE          write the summary as JSON                 [LOAD_JSON]
    --seed N             same choices on every run                 [LOAD_SEED, 1]

The address mode works through the `X-Test-Client-IP` header, which only a test proxy passes
on as the client address. Behind the real proxy everyone comes from the machine that runs this
script, which is the shared-address case.

The accounts come from `cli seed-load N`. On a database with only those accounts the script
makes its own issues; help-desk roles need a service desk project and fall back to ordinary
work when there is none. Standard library only.
"""

from __future__ import annotations

import argparse
import datetime
import http.client
import json
import os
import random
import ssl
import sys
import threading
import time
import urllib.parse

API = "/api/v1"
WORDS = (
    "invoice payment order release server deploy login page form error crash slow timeout export "
    "import email reminder contract renewal budget audit policy claim office laptop printer network "
    "access password account training meeting design feedback survey campaign website mobile "
    "database backup migration report customer urgent pending approved missing broken failed"
).split()

# What one person does, and how often (weights). See the flows in Person.
STAFF_ACTIONS = [
    ("home", 9), ("my_work", 10), ("projects", 4), ("board", 16), ("issue_list", 8), ("open_issue", 18),
    ("search", 5), ("notifications", 3), ("create_issue", 3), ("edit_issue", 5), ("move_card", 4),
    ("comment", 5), ("log_time", 3), ("timesheet", 4), ("calendar", 2), ("attach_file", 1),
]
AGENT_ACTIONS = [
    ("queue", 28), ("open_ticket", 24), ("reply_ticket", 10), ("internal_note", 6), ("ticket_status", 6),
    ("ticket_level", 2), ("log_time", 3), ("my_work", 6), ("notifications", 4), ("search", 4),
    ("board", 4), ("home", 3),
]
REQUESTER_ACTIONS = [
    ("portal_home", 26), ("portal_ticket", 26), ("portal_raise", 8), ("portal_reply", 12), ("portal_closed", 5),
    ("portal_resolve", 2), ("portal_rate", 2), ("home", 5), ("my_work", 5), ("open_issue", 6), ("notifications", 3),
]
MANAGER_ACTIONS = [
    ("support_overview", 26), ("sla_report", 22), ("time_report", 18), ("queue", 12), ("open_ticket", 8),
    ("home", 5), ("my_work", 5), ("notifications", 4),
]
# Requests that are fine to answer with these codes (two people changed the same thing).
SOFT_STATUSES = {409}
# Signing in waits its turn when many people arrive at once; longer than this is a failure.
SIGN_IN_LIMIT_MS = 5000


def persona(number: int, support_share: float) -> str:
    """staff, agent, requester or manager; the same answer for a number on every run.

    A volume seed that wants agents and managers to be desk members can use the same rule:
    support when (number * 37) % 100 < share * 100, and then by (number * 53) % 20:
    0-9 agent, 10-16 requester, 17-19 manager.
    """
    if (number * 37) % 100 >= round(support_share * 100):
        return "staff"
    role = (number * 53) % 20
    return "agent" if role < 10 else "requester" if role < 17 else "manager"


class Stats:
    """Thread-safe timings. Sign-in is always counted; other requests from `steady_from` on."""

    def __init__(self, started: float, steady_from: float) -> None:
        self.lock = threading.Lock()
        self.started = started
        self.steady_from = steady_from
        self.timings: dict[str, list[float]] = {}
        self.statuses: dict[str, dict[str, int]] = {}
        self.bytes: dict[str, int] = {}
        self.timeline: dict[int, list[float]] = {}
        self.timeline_errors: dict[int, int] = {}
        self.ramp_requests = 0
        self.notes: dict[str, int] = {}
        self.signed_in: list[float] = []
        self.calls: list[tuple[float, float, str, bool]] = []  # began, seconds, status, is an API call

    def record(self, name: str, began: float, seconds: float, status: str, size: int) -> None:
        with self.lock:
            bucket = int((began - self.started) // 10)
            self.timeline.setdefault(bucket, []).append(seconds)
            failed = not (status.startswith("2") or status == "304")
            if failed:
                self.timeline_errors[bucket] = self.timeline_errors.get(bucket, 0) + 1
            if name not in ("POST /auth/login", "(connect)"):
                self.calls.append((began - self.started, seconds, status, not name.startswith("web ")))
            if began < self.steady_from and name != "POST /auth/login":
                self.ramp_requests += 1
                if not failed:
                    return  # errors during the sign-in storm still count
            self.timings.setdefault(name, []).append(seconds)
            by_status = self.statuses.setdefault(name, {})
            by_status[status] = by_status.get(status, 0) + 1
            self.bytes[name] = self.bytes.get(name, 0) + size

    def note(self, text: str) -> None:
        with self.lock:
            self.notes[text] = self.notes.get(text, 0) + 1


class Client:
    """One person's browser: a kept-alive HTTPS connection and a cookie jar."""

    def __init__(self, base: str, stats: Stats, client_ip: str | None) -> None:
        url = urllib.parse.urlsplit(base)
        self.host = url.hostname or "localhost"
        self.port = url.port or (443 if url.scheme == "https" else 80)
        self.secure = url.scheme == "https"
        self.origin = f"{url.scheme}://{url.netloc}"
        self.stats = stats
        self.client_ip = client_ip
        self.cookies: dict[str, str] = {}
        self.conn: http.client.HTTPConnection | None = None
        self.last_used = 0.0
        self.csrf = ""

    def _connect(self) -> None:
        began = time.time()
        if self.secure:
            context = ssl.create_default_context()
            context.check_hostname = False
            context.verify_mode = ssl.CERT_NONE  # test stacks use an internal or self-signed CA
            self.conn = http.client.HTTPSConnection(self.host, self.port, context=context, timeout=30)
        else:
            self.conn = http.client.HTTPConnection(self.host, self.port, timeout=30)
        try:
            self.conn.connect()
        except OSError as exc:
            self.conn = None
            self.stats.record("(connect)", began, time.time() - began, type(exc).__name__, 0)
            raise
        self.stats.record("(connect)", began, time.time() - began, "200", 0)

    def close(self) -> None:
        if self.conn is not None:
            try:
                self.conn.close()
            except OSError:
                pass
        self.conn = None

    def request(
        self, name: str, method: str, path: str, body: object | None = None, *,
        headers: dict[str, str] | None = None, raw: bytes | None = None, ok: tuple[int, ...] = (),
    ) -> tuple[int, dict[str, str], object]:
        """Returns (status, headers, parsed JSON or None). Status 0 means no answer at all."""
        data = raw if raw is not None else json.dumps(body).encode() if body is not None else None
        send = {"Accept": "application/json", "User-Agent": "planwise-load-test"}
        if data is not None:
            send["Content-Type"] = "application/json"
        if method not in ("GET", "HEAD"):
            send["X-CSRF-Token"] = self.csrf
            send["Origin"] = self.origin
        if self.cookies:
            send["Cookie"] = "; ".join(f"{k}={v}" for k, v in self.cookies.items())
        if self.client_ip:
            send["X-Test-Client-IP"] = self.client_ip
        send.update(headers or {})
        for attempt in (1, 2):
            # Proxies close idle connections; a browser would quietly open a new one too.
            reused = self.conn is not None
            if reused and time.time() - self.last_used > 4:
                self.close()
                reused = False
            try:
                if self.conn is None:
                    self._connect()
            except OSError:
                return 0, {}, None
            began = time.time()
            try:
                assert self.conn is not None
                self.conn.request(method, path, body=data, headers=send)
                response = self.conn.getresponse()
                payload = response.read()
            except (http.client.HTTPException, OSError) as exc:
                self.close()
                if reused and attempt == 1 and isinstance(exc, (http.client.RemoteDisconnected, ConnectionResetError, BrokenPipeError)):
                    continue  # the kept-alive connection had gone away
                self.stats.record(name, began, time.time() - began, type(exc).__name__, 0)
                return 0, {}, None
            self.last_used = time.time()
            status = response.status
            label = "2xx" if status in ok else str(status)
            self.stats.record(name, began, self.last_used - began, label, len(payload))
            for cookie in response.headers.get_all("Set-Cookie") or []:
                pair = cookie.split(";", 1)[0]
                key, _, value = pair.partition("=")
                if value and "max-age=0" not in cookie.lower():
                    self.cookies[key.strip()] = value.strip()
                else:
                    self.cookies.pop(key.strip(), None)
            parsed: object = None
            if payload and "json" in (response.headers.get("Content-Type") or ""):
                try:
                    parsed = json.loads(payload)
                except ValueError:
                    parsed = None
            return status, {k.lower(): v for k, v in response.headers.items()}, parsed
        return 0, {}, None


class Person:
    def __init__(self, number: int, args: argparse.Namespace, stats: Stats, rng: random.Random) -> None:
        self.number = number
        self.args = args
        self.stats = stats
        self.rng = rng
        self.email = args.email.format(n=number)
        ip = "198.51.100.10" if args.ip_mode == "shared" else f"10.{number // 62500 % 250}.{number // 250 % 250}.{number % 250 + 1}"
        self.http = Client(args.base_url, stats, ip)
        self.role = persona(number, args.support_share)
        self.user_id = ""
        self.is_admin = False
        self.today = datetime.datetime.now(datetime.timezone.utc).date()
        self.my_projects: list[dict] = []
        self.desks: list[dict] = []          # desk projects this person is a member of
        self.context_at: dict[str, float] = {}
        self.pickers: dict[str, tuple[float, list[dict]]] = {}
        self.statuses: dict[str, list[dict]] = {}
        self.members: dict[str, list[dict]] = {}
        self.boards: dict[str, dict] = {}    # project key -> {"etag", "columns", "issues"}
        self.issues: dict[str, list[str]] = {}  # project key -> issue keys seen
        self.mine: list[str] = []
        self.tickets: list[str] = []         # desk tickets seen in a queue
        self.portal_desks: list[dict] | None = None
        self.portal_open: list[str] = []
        self.closed_tickets: list[str] = []
        self.unread: list[str] = []
        self.page: tuple[str, str] = ("", "")  # what is on screen: decides the page poll
        self.next_poll: dict[str, float] = {}

    # --- plumbing -------------------------------------------------------------------
    def get(self, name: str, path: str, **kw: object) -> object:
        status, _, data = self.http.request("GET " + name, "GET", API + path, **kw)  # type: ignore[arg-type]
        return data if status == 200 else None

    def send(self, method: str, name: str, path: str, body: object | None = None, **kw: object) -> object:
        status, _, data = self.http.request(f"{method} {name}", method, API + path, body, ok=tuple(SOFT_STATUSES), **kw)  # type: ignore[arg-type]
        return data if 200 <= status < 300 else None

    def web(self, name: str, path: str) -> None:
        """Now and then the page itself is loaded from the web server (first visit, new tab, reload)."""
        if self.rng.random() < self.args.page_share:
            self.http.request("web " + name, "GET", path, headers={"Accept": "text/html"})

    def text(self, low: int, high: int) -> str:
        return " ".join(self.rng.choice(WORDS) for _ in range(self.rng.randint(low, high))).capitalize()

    def pick_project(self, *, write: bool = False, desk: bool | None = None) -> dict | None:
        pool = [p for p in self.my_projects if (not write or p.get("role") in ("member", "admin"))
                and (desk is None or bool(p.get("service_desk_enabled")) == desk)]
        if not pool:
            return None
        weights = [5 + int(p.get("open_issues") or 0) for p in pool]
        return self.rng.choices(pool, weights)[0]

    def remember(self, key: str, issue_keys: list[str]) -> None:
        seen = self.issues.setdefault(key, [])
        seen.extend(k for k in issue_keys if k)
        del seen[:-400]

    def pick_issue(self, *, write: bool = False, mine: bool = False) -> str | None:
        if mine and self.mine:
            return self.rng.choice(self.mine)
        project = self.pick_project(write=write)
        if project is None:
            return None
        key = project["key"]
        if not self.issues.get(key):
            self.issue_list(project)
        if not self.issues.get(key) and project.get("role") in ("member", "admin"):
            self.create_issue(project)
        return self.rng.choice(self.issues[key]) if self.issues.get(key) else None

    def project_context(self, key: str) -> None:
        """The project layout's data; the web app keeps it for 60 seconds."""
        if time.time() - self.context_at.get(key, 0) < 60:
            return
        self.context_at[key] = time.time()
        self.get("/projects/{key}", f"/projects/{key}")
        statuses = self.get("/projects/{key}/statuses", f"/projects/{key}/statuses")
        if isinstance(statuses, list):
            self.statuses[key] = statuses
        self.get("/projects/{key}/labels", f"/projects/{key}/labels")
        members = self.get("/projects/{key}/members", f"/projects/{key}/members")
        if isinstance(members, list):
            self.members[key] = members

    # --- sign-in and background polling --------------------------------------------------
    def sign_in(self, stop_at: float) -> bool:
        for _ in range(6):
            if time.time() >= stop_at:
                return False
            status, headers, me = self.http.request(
                "POST /auth/login", "POST", API + "/auth/login", {"email": self.email, "password": self.args.password})
            if status == 200 and isinstance(me, dict):
                self.http.csrf = me.get("csrf_token", "")
                self.user_id = (me.get("user") or {}).get("id", "")
                self.is_admin = bool((me.get("user") or {}).get("is_admin"))
                with self.stats.lock:
                    self.stats.signed_in.append(time.time() - self.stats.started)
                return True
            if status in (401, 403, 404, 422):
                self.stats.note(f"sign-in refused with {status} (is the account seeded?)")
                return False
            wait = headers.get("retry-after", "")
            time.sleep(min(30.0, float(wait)) if wait.isdigit() else self.rng.uniform(3, 8))
        self.stats.note("gave up signing in after 6 tries")
        return False

    def load_projects(self) -> None:
        projects = self.get("/projects", "/projects")
        if isinstance(projects, list):
            self.my_projects = [p for p in projects if not p.get("is_archived")]
            self.desks = [p for p in self.my_projects if p.get("service_desk_enabled")]

    def poll(self, now: float) -> None:
        """Whatever the web app would refetch by itself by now."""
        def due(what: str, every: float) -> bool:
            if now >= self.next_poll.get(what, 0):
                self.next_poll[what] = now + every
                return True
            return False

        if due("bell", 60):
            self.get("/notifications/unread-count", "/notifications/unread-count")
        if due("activity", 60) and now > self.next_poll.get("activity-start", 0):
            self.send("POST", "/auth/activity", "/auth/activity")
        if due("me", 300) and now > self.next_poll.get("activity-start", 0):
            self.get("/auth/me", "/auth/me")
        kind, key = self.page
        if kind == "board" and due("page", 20):
            self.fetch_board(key)
        elif kind == "my_work" and due("page", 60):
            self.get("/my-work", "/my-work")
        elif kind == "queue" and due("page", 60):
            self.get("/projects/{key}/queue", f"/projects/{key}/queue?view=open")

    def show(self, kind: str, key: str = "", every: float = 0) -> None:
        self.page = (kind, key)
        self.next_poll["page"] = time.time() + every

    def idle(self, seconds: float, stop_at: float) -> None:
        end = min(time.time() + seconds, stop_at)
        while True:
            now = time.time()
            if now >= end:
                return
            self.poll(now)
            waits = [self.next_poll[k] for k in ("bell", "activity", "me") if k in self.next_poll]
            if self.page[0] in ("board", "my_work", "queue"):
                waits.append(self.next_poll.get("page", end))
            time.sleep(max(0.05, min([end, *waits]) - time.time()))

    def run(self, start_at: float, stop_at: float) -> None:
        time.sleep(max(0.0, start_at - time.time()))
        if not self.sign_in(stop_at):
            return
        self.next_poll["activity-start"] = time.time() + 30
        self.get("/auth/me", "/auth/me")
        self.poll(time.time())
        self.load_projects()
        if self.role in ("agent", "manager") and not self.desks:
            self.role = "requester"
        if self.role == "requester":
            self.portal_home()
            if self.portal_desks == []:
                self.stats.note("no service desk: help-desk people do ordinary work")
                self.role = "staff"
        if self.role != "requester":
            self.home()
        actions = {"staff": STAFF_ACTIONS, "agent": AGENT_ACTIONS, "requester": REQUESTER_ACTIONS, "manager": MANAGER_ACTIONS}[self.role]
        names, weights = [a for a, _ in actions], [w for _, w in actions]
        with self.stats.lock:
            self.stats.notes[f"role:{self.role}"] = self.stats.notes.get(f"role:{self.role}", 0) + 1
        while True:
            self.idle(self.rng.uniform(0.4, 1.6) * self.args.think, stop_at)
            if time.time() >= stop_at:
                break
            try:
                getattr(self, self.rng.choices(names, weights)[0])()
            except (KeyError, IndexError, TypeError, AttributeError) as exc:
                self.stats.note(f"script error: {type(exc).__name__}: {exc}")  # an answer had an unexpected shape
        self.http.close()

    # --- everyday work --------------------------------------------------------------------
    def home(self) -> None:
        self.web("/", "/")
        data = self.get("/home", "/home")
        if isinstance(data, dict):
            try:
                self.today = datetime.date.fromisoformat(str(data.get("today")))
            except ValueError:
                pass
        self.show("home")

    def my_work(self) -> None:
        self.web("/my-work", "/my-work")
        data = self.get("/my-work", "/my-work")
        if isinstance(data, dict):
            keys = [i.get("key") for group in data.values() if isinstance(group, list) for i in group if isinstance(i, dict)]
            self.mine = [k for k in keys if k][:200] or self.mine
        self.show("my_work", every=60)

    def projects(self) -> None:  # the projects page
        self.web("/projects", "/projects")
        self.load_projects()
        self.get("/project-groups", "/project-groups")
        self.show("projects")

    def fetch_board(self, key: str) -> None:
        known = self.boards.get(key)
        headers = {"If-None-Match": known["etag"]} if known and known.get("etag") else {}
        status, got, data = self.http.request(
            "GET /projects/{key}/board", "GET", f"{API}/projects/{key}/board?column_limit=200&sprint=active", headers=headers)
        if status == 200 and isinstance(data, dict):
            issues = data.get("issues") or []
            self.boards[key] = {"etag": got.get("etag", ""), "columns": data.get("columns") or [],
                               "issues": {i["id"]: i["key"] for i in issues if "id" in i and "key" in i}}
            self.remember(key, [i.get("key") for i in issues])

    def board(self, project: dict | None = None) -> None:
        project = project or self.pick_project()
        if project is None:
            return self.home()
        key = project["key"]
        self.web("/p/[key]", f"/p/{key}")
        self.project_context(key)
        self.fetch_board(key)
        self.show("board", key, every=20)

    def issue_list(self, project: dict | None = None) -> None:
        project = project or self.pick_project()
        if project is None:
            return self.home()
        key = project["key"]
        self.web("/p/[key]/list", f"/p/{key}/list")
        self.project_context(key)
        query = self.rng.choice([
            "sort=updated", "sort=updated&open_only=true", "category=todo&category=in_progress&sort=priority",
            "assignee=me&open_only=true", "type=bug&open_only=true&sort=created", "priority=1&priority=2&sort=due",
            "sort=key", "category=done&sort=updated",
        ])
        data = self.get("/projects/{key}/issues", f"/projects/{key}/issues?limit=50&{query}")
        if isinstance(data, dict):
            items = data.get("items") or data.get("issues") or []
            self.remember(key, [i.get("key") for i in items if isinstance(i, dict)])
            cursor = data.get("next_cursor")
            if cursor and self.rng.random() < 0.25:  # scroll to the next page
                self.get("/projects/{key}/issues", f"/projects/{key}/issues?limit=50&{query}&cursor={urllib.parse.quote(cursor)}")
        self.show("list", key)

    def open_issue(self, issue_key: str | None = None) -> str | None:
        issue_key = issue_key or self.pick_issue(mine=self.rng.random() < 0.4)
        if issue_key is None:
            return None
        self.web("/i/[key]", f"/i/{issue_key}")
        if self.get("/issues/{key}", f"/issues/{issue_key}") is None:
            return None
        self.project_context(issue_key.rsplit("-", 1)[0])
        self.get("/issues/{key}/comments", f"/issues/{issue_key}/comments")
        self.get("/issues/{key}/history", f"/issues/{issue_key}/history")
        self.get("/issues/{key}/attachments", f"/issues/{issue_key}/attachments")
        self.get("/issues/{key}/time-logs", f"/issues/{issue_key}/time-logs")
        self.show("issue", issue_key)
        return issue_key

    def search(self) -> None:
        self.web("/search", "/search")
        if self.rng.random() < 0.3:
            self.get("/saved-filters", "/saved-filters")
        words = urllib.parse.quote(" ".join(self.rng.sample(WORDS, self.rng.choice([1, 1, 2]))))
        project = self.pick_project()
        scope = f"&project={project['key']}" if project and self.rng.random() < 0.3 else ""
        data = self.get("/search", f"/search?q={words}{scope}")
        if isinstance(data, dict) and self.rng.random() < 0.5:
            items = [i.get("key") for i in data.get("items") or [] if isinstance(i, dict)]
            if items:
                self.open_issue(self.rng.choice(items))
                return
        self.show("search")

    def notifications(self) -> None:
        data = self.get("/notifications", "/notifications?limit=15")
        if isinstance(data, dict):
            unread = [n for n in data.get("items") or [] if isinstance(n, dict) and not n.get("read_at")]
            roll = self.rng.random()
            if unread and roll < 0.6:
                item = self.rng.choice(unread)
                self.send("POST", "/notifications/{id}/read", f"/notifications/{item['id']}/read")
                if item.get("issue_key") and self.role != "requester":
                    self.open_issue(item["issue_key"])
            elif unread and roll < 0.68:
                self.send("POST", "/notifications/read-all", "/notifications/read-all")
            self.get("/notifications/unread-count", "/notifications/unread-count")

    def create_issue(self, project: dict | None = None) -> None:
        project = project or self.pick_project(write=True, desk=False) or self.pick_project(write=True)
        if project is None:
            return
        key = project["key"]
        created = self.send("POST", "/projects/{key}/issues", f"/projects/{key}/issues", {
            "title": self.text(3, 8), "description_md": self.text(15, 80) + ".",
            "type": self.rng.choice(["task", "task", "task", "bug", "story"]), "priority": self.rng.choice([2, 3, 3, 3, 4]),
        })
        if isinstance(created, dict) and created.get("key"):
            self.remember(key, [created["key"]])
            self.mine.append(created["key"])

    def edit_issue(self) -> None:
        issue_key = self.open_issue(self.pick_issue(write=True))
        if issue_key is None:
            return
        self.idle(min(3.0, self.args.think / 4), time.time() + 3)
        roll = self.rng.random()
        if roll < 0.4:
            change: dict = {"priority": self.rng.randint(1, 5)}
        elif roll < 0.7:
            change = {"due_date": (self.today + datetime.timedelta(days=self.rng.randint(1, 30))).isoformat()}
        elif roll < 0.9 and self.user_id:
            change = {"assignee_id": self.user_id}
        else:
            change = {"estimate_hours": self.rng.choice([1, 2, 4, 8, 16])}
        self.send("PATCH", "/issues/{key}", f"/issues/{issue_key}", change)

    def move_card(self) -> None:
        project = self.pick_project(write=True)
        if project is None:
            return
        key = project["key"]
        if self.page != ("board", key) or key not in self.boards:
            self.board(project)
        board = self.boards.get(key)
        if not board:
            return
        columns = [c for c in board["columns"] if c.get("issue_ids")]
        if not columns or len(board["columns"]) < 2:
            return
        source = self.rng.choice(columns)
        position = board["columns"].index(source)
        target = board["columns"][min(position + 1, len(board["columns"]) - 1) if self.rng.random() < 0.8 else max(position - 1, 0)]
        issue_id = self.rng.choice(source["issue_ids"])
        issue_key = board["issues"].get(issue_id)
        others = [i for i in target.get("issue_ids") or [] if i != issue_id]
        if issue_key is None:
            return
        self.send("POST", "/issues/{key}/move", f"/issues/{issue_key}/move", {
            "status_id": target["id"], "after_id": None, "before_id": others[0] if others and self.rng.random() < 0.5 else None})
        self.fetch_board(key)  # the web app reloads the board after a move

    def comment(self) -> None:
        issue_key = self.open_issue(self.pick_issue(write=True, mine=self.rng.random() < 0.5))
        if issue_key is None:
            return
        self.idle(min(4.0, self.args.think / 3), time.time() + 4)
        self.send("POST", "/issues/{key}/comments", f"/issues/{issue_key}/comments", {"body_md": self.text(6, 50) + "."})
        self.get("/issues/{key}/comments", f"/issues/{issue_key}/comments")

    def log_time(self) -> None:
        if self.role == "agent" and self.tickets:
            issue_key: str | None = self.rng.choice(self.tickets)
        else:
            issue_key = self.pick_issue(write=True, mine=True)
        if not issue_key:
            return
        self.send("POST", "/issues/{key}/time-logs", f"/issues/{issue_key}/time-logs", {
            "log_date": self.today.isoformat(), "hours": self.rng.choice([0.25, 0.5, 1, 1.5, 2]), "note": self.text(2, 5)})
        self.get("/issues/{key}/time-logs", f"/issues/{issue_key}/time-logs")

    def timesheet(self) -> None:
        self.web("/timesheet", "/timesheet")
        monday = self.today - datetime.timedelta(days=self.today.weekday() + 7 * self.rng.choice([0, 0, 0, 1]))
        self.get("/timesheet", f"/timesheet?week={monday.isoformat()}")
        self.show("timesheet")
        if self.rng.random() < 0.4:
            issue_key = self.pick_issue(write=True, mine=True)
            if issue_key:
                day = monday + datetime.timedelta(days=self.rng.randint(0, 4))
                self.send("PUT", "/issues/{key}/time-logs/day", f"/issues/{issue_key}/time-logs/day",
                          {"log_date": min(day, self.today).isoformat(), "hours": self.rng.choice([1, 2, 3, 4])})
                self.get("/timesheet", f"/timesheet?week={monday.isoformat()}")

    def calendar(self) -> None:
        self.web("/calendar", "/calendar")
        first = self.today.replace(day=1)
        last = (first + datetime.timedelta(days=32)).replace(day=1) - datetime.timedelta(days=1)
        self.get("/calendar", f"/calendar?from={first.isoformat()}&to={last.isoformat()}")
        self.show("calendar")

    def attach_file(self) -> None:
        issue_key = self.open_issue(self.pick_issue(write=True))
        if issue_key is None:
            return
        key = issue_key.rsplit("-", 1)[0]
        content = (self.text(40, 60) + "\n").encode() * self.rng.randint(20, 200)  # 5 to 80 KB of text
        status, _, upload = self.http.request(
            "POST /projects/{key}/uploads", "POST", f"{API}/projects/{key}/uploads", raw=content,
            headers={"Content-Type": "text/plain", "X-Filename": f"notes-{self.number}.txt"})
        if status != 201 or not isinstance(upload, dict):
            return
        self.send("POST", "/issues/{key}/attachments", f"/issues/{issue_key}/attachments", {"attachment_ids": [upload["id"]]})
        self.http.request("GET /attachments/{id}/content", "GET", f"{API}/attachments/{upload['id']}/content")

    # --- help desk: agents -----------------------------------------------------------------
    def queue(self) -> None:
        desk = self.rng.choice(self.desks) if self.desks else None
        if desk is None:
            return self.my_work()
        key = desk["key"]
        self.web("/p/[key]/queue", f"/p/{key}/queue")
        self.project_context(key)
        if time.time() - self.context_at.get("desk:" + key, 0) > 60:
            self.context_at["desk:" + key] = time.time()
            self.get("/projects/{key}/service-desk", f"/projects/{key}/service-desk")
            self.get("/clients", "/clients")
        view = self.rng.choice(["open"] * 10 + ["mine"] * 5 + ["unassigned"] * 2 + ["breached"] * 2 + ["waiting_on_requester"])
        data = self.get("/projects/{key}/queue", f"/projects/{key}/queue?view={view}")
        if isinstance(data, dict):
            keys = [(i.get("issue") or {}).get("key") for i in data.get("items") or [] if isinstance(i, dict)]
            self.tickets = [k for k in keys if k] or self.tickets
        self.show("queue", key, every=60)

    def a_ticket(self) -> str | None:
        if not self.tickets:
            self.queue()
        return self.rng.choice(self.tickets) if self.tickets else None

    def open_ticket(self) -> None:
        ticket = self.a_ticket()
        if ticket:
            self.open_issue(ticket)

    def reply_ticket(self, internal: bool = False) -> None:
        ticket = self.a_ticket()
        if ticket is None or self.open_issue(ticket) is None:
            return
        self.idle(min(5.0, self.args.think / 3), time.time() + 5)
        body: dict = {"body_md": self.text(8, 60) + "."}
        if internal:
            body["is_internal"] = True
        self.send("POST", "/issues/{key}/comments", f"/issues/{ticket}/comments", body)
        self.get("/issues/{key}/comments", f"/issues/{ticket}/comments")

    def internal_note(self) -> None:
        self.reply_ticket(internal=True)

    def ticket_status(self) -> None:
        ticket = self.a_ticket()
        if ticket is None or self.open_issue(ticket) is None:
            return
        statuses = self.statuses.get(ticket.rsplit("-", 1)[0]) or []
        wanted = self.rng.choice(["in_progress", "in_progress", "done"])
        target = next((s for s in statuses if s.get("category") == wanted), None)
        change: dict = {"status_id": target["id"]} if target else {"priority": self.rng.randint(1, 4)}
        if self.rng.random() < 0.3 and self.user_id:
            change["assignee_id"] = self.user_id
        self.send("PATCH", "/issues/{key}", f"/issues/{ticket}", change)

    def ticket_level(self) -> None:
        ticket = self.a_ticket()
        if ticket and self.open_issue(ticket):
            self.send("PATCH", "/issues/{key}/ticket", f"/issues/{ticket}/ticket", {"level": self.rng.choice(["L1", "L2", "L3"])})

    # --- help desk: requesters (the portal) ----------------------------------------------------
    def portal_home(self) -> None:
        self.web("/portal", "/portal")
        if self.portal_desks is None:
            desks = self.get("/portal/desks", "/portal/desks")
            if isinstance(desks, list):  # a failed request is asked again next time
                self.portal_desks = [d for d in desks if d.get("request_types")]
        tickets = self.get("/portal/tickets", "/portal/tickets?state=open")
        if isinstance(tickets, list):
            self.portal_open = [t.get("key") for t in tickets if isinstance(t, dict) and t.get("key")]
        self.show("portal")

    def portal_closed(self) -> None:
        tickets = self.get("/portal/tickets", "/portal/tickets?state=closed")
        if isinstance(tickets, list):
            self.closed_tickets = [t.get("key") for t in tickets if isinstance(t, dict) and t.get("key")]
        self.show("portal")

    def portal_ticket(self) -> str | None:
        known = self.portal_open + self.closed_tickets[:20]
        if not known:
            self.portal_raise()
            known = self.portal_open
        if not known:
            return None
        ticket = self.rng.choice(known)
        self.web("/portal/t/[key]", f"/portal/t/{ticket}")
        self.get("/portal/tickets/{key}", f"/portal/tickets/{ticket}")
        self.show("portal")
        return ticket

    def portal_raise(self) -> None:
        if not self.portal_desks:
            return
        desk = self.rng.choice(self.portal_desks)
        self.web("/portal/new", "/portal/new")
        description = self.text(15, 70) + "."
        if self.rng.random() < 0.3:
            self.send("POST", "/markdown/preview", "/markdown/preview", {"text": description})
        created = self.send("POST", "/portal/desks/{key}/tickets", f"/portal/desks/{desk['key']}/tickets", {
            "request_type_id": self.rng.choice(desk["request_types"])["id"], "title": self.text(3, 8), "description": description})
        if isinstance(created, dict) and created.get("key"):
            self.portal_open.append(created["key"])

    def portal_reply(self) -> None:
        if not self.portal_open:
            self.portal_home()
        if not self.portal_open:
            return self.portal_raise()
        ticket = self.rng.choice(self.portal_open)
        self.get("/portal/tickets/{key}", f"/portal/tickets/{ticket}")
        self.idle(min(4.0, self.args.think / 3), time.time() + 4)
        self.send("POST", "/portal/tickets/{key}/comments", f"/portal/tickets/{ticket}/comments", {"body": self.text(6, 40) + "."})
        self.get("/portal/tickets/{key}", f"/portal/tickets/{ticket}")

    def portal_resolve(self) -> None:
        if len(self.portal_open) < 2:
            return self.portal_home()
        ticket = self.portal_open.pop(self.rng.randrange(len(self.portal_open)))
        if self.send("POST", "/portal/tickets/{key}/resolve", f"/portal/tickets/{ticket}/resolve") is not None:
            self.closed_tickets.insert(0, ticket)

    def portal_rate(self) -> None:
        if not self.closed_tickets:
            return self.portal_closed()
        ticket = self.rng.choice(self.closed_tickets)
        self.send("PUT", "/portal/tickets/{key}/rating", f"/portal/tickets/{ticket}/rating",
                  {"satisfaction": self.rng.choice([3, 4, 4, 5, 5]), "comment": self.text(0, 8)})

    # --- help desk: managers ----------------------------------------------------------------------
    # The Support page, one step per tab. The requests and their parameters are the web app's
    # (web/src/components/support): keep the two in step.
    def day(self, days_ago: int) -> str:
        return (self.today - datetime.timedelta(days=days_ago)).isoformat()

    def picker(self, path: str) -> list[dict]:
        """The list behind a filter's picker. The web app keeps an answer for 15 seconds."""
        kept = self.pickers.get(path)
        if kept is None or time.time() - kept[0] >= 15:
            data = self.get(path, path)
            if isinstance(data, dict):  # GET /admin/users answers {"users": [...]}
                data = data.get("users")
            kept = self.pickers[path] = (time.time(), data if isinstance(data, list) else [])
        return kept[1]

    def support_overview(self) -> None:
        """Overview tab: every ticket, or the tickets raised between two dates."""
        self.web("/support", "/support")
        dates = {}
        if self.rng.random() < 0.5:
            dates = {"from": self.day(self.rng.choice([7, 30, 30, 90])), "to": self.day(0)}
        data = self.get("/support/overview", "/support/overview" + ("?" + urllib.parse.urlencode(dates) if dates else ""))
        self.show("support")
        rows = [r for r in data.get("by_client") or [] if isinstance(r, dict)] if isinstance(data, dict) else []
        if rows and self.rng.random() < 0.25:  # open one client's row: its open tickets, desk by desk
            client = self.rng.choice(rows).get("client") or {}
            self.picker("/support/desks")
            self.get("/support/client-tickets", "/support/client-tickets?" + urllib.parse.urlencode({"client_id": client.get("id") or "none"}))

    def sla_report(self) -> None:
        """SLA report tab. As opened it shows the targets due in the last 30 days, and it asks for
        100 rows at a time ("Show more" asks for 100 more, up to 500)."""
        self.web("/support", "/support?tab=sla")
        desks = self.picker("/support/desks")
        clients = self.picker("/clients")
        filters: dict[str, str] = {}  # in the order the web app writes them
        if self.rng.random() < 0.3:
            filters["level"] = self.rng.choice(["L1", "L2", "L3"])
        if clients and self.rng.random() < 0.15:
            filters["client_id"] = self.rng.choice(clients)["id"]
        if desks and self.rng.random() < 0.3:
            filters["project_key"] = self.rng.choice(desks)["key"]
        due_from = self.rng.choice([30] * 7 + [7, 90, None])  # None: "Due from" emptied, all dates
        if due_from is not None:
            filters["from"] = self.day(due_from)
        if self.rng.random() < 0.1:
            filters["to"] = self.day(0)
        limit = 100
        while True:
            data = self.get("/support/sla-report", "/support/sla-report?" + urllib.parse.urlencode({**filters, "limit": limit}))
            shown = len(data.get("items") or []) if isinstance(data, dict) else 0
            more = isinstance(data, dict) and int(data.get("total") or 0) > shown
            if not more or limit >= 500 or self.rng.random() >= 0.2:
                break
            limit += 100
        self.show("support")

    def time_report(self) -> None:
        """Time report tab: this week as opened, another week with the arrows, at most 92 days.
        The page shows totals only, so it asks for the answer without the detail rows."""
        self.web("/support", "/support?tab=time")
        clients = self.picker("/clients")
        people = self.picker("/admin/users") if self.is_admin else []  # the Person filter is the admins'
        monday = self.today - datetime.timedelta(days=self.today.weekday() + 7 * self.rng.choice([0, 0, 0, 0, 1, 1, 2]))
        query = {"from": monday.isoformat(), "to": (monday + datetime.timedelta(days=6)).isoformat()}
        if self.rng.random() < 0.15:  # typed dates: a month or a quarter
            query = {"from": self.day(self.rng.choice([30, 90])), "to": self.day(0)}
        if people and self.rng.random() < 0.3:
            query["user_id"] = self.rng.choice(people)["id"]
        if clients and self.rng.random() < 0.2:
            query["client_id"] = self.rng.choice(clients)["id"]
        query["include_rows"] = "false"
        self.get("/support/time-report", "/support/time-report?" + urllib.parse.urlencode(query))
        self.show("support")


def percentile(values: list[float], share: float) -> float:
    if not values:
        return 0.0
    return values[min(len(values) - 1, max(0, int(len(values) * share + 0.999999) - 1))]


def summarise(args: argparse.Namespace, stats: Stats, elapsed: float) -> dict:
    steady_seconds = max(1.0, elapsed - args.ramp)
    endpoints = {}
    totals: dict[str, int] = {}
    slow = []
    for name in sorted(stats.timings):
        values = sorted(stats.timings[name])
        statuses = stats.statuses.get(name, {})
        errors = {s: n for s, n in statuses.items() if not (s.startswith("2") or s == "304")}
        for status, count in statuses.items():
            totals[status] = totals.get(status, 0) + count
        entry = {
            "count": len(values), "errors": errors,
            "p50_ms": round(percentile(values, 0.50) * 1000, 1), "p95_ms": round(percentile(values, 0.95) * 1000, 1),
            "p99_ms": round(percentile(values, 0.99) * 1000, 1), "max_ms": round(values[-1] * 1000, 1),
            "mean_ms": round(sum(values) / len(values) * 1000, 1),
            "mean_bytes": round(stats.bytes.get(name, 0) / len(values)),
        }
        endpoints[name] = entry
        if len(values) >= 20 and name not in ("POST /auth/login", "(connect)"):
            slow.append((entry["p95_ms"], name))
    api_values = sorted(v for name, values in stats.timings.items()
                        if name not in ("POST /auth/login", "(connect)") and not name.startswith("web ") for v in values)
    requests = sum(totals.values()) - endpoints.get("(connect)", {}).get("count", 0)
    failed = sum(n for s, n in totals.items() if not (s.startswith("2") or s == "304"))
    hard = sum(n for s, n in totals.items() if s == "429" or s.startswith("5") or not s[:1].isdigit())
    login = endpoints.get("POST /auth/login", {})
    timeline = [{"second": bucket * 10, "requests": len(values), "errors": stats.timeline_errors.get(bucket, 0),
                 "p95_ms": round(percentile(sorted(values), 0.95) * 1000, 1)} for bucket, values in sorted(stats.timeline.items())]
    worst = sorted(slow, reverse=True)[:10]
    worst_p95 = worst[0][0] if worst else 0.0
    roles = {k[5:]: v for k, v in stats.notes.items() if k.startswith("role:")}
    signed_in = sorted(stats.signed_in)
    # Two phases: the sign-in storm (until the ramp-up is over and the last person is in) and
    # the steady work after it. A run can fail in the first and be fine in the second.
    def bad(status: str) -> bool:
        return not (status.startswith("2") or status == "304")

    def hard_failure(status: str) -> bool:  # refused for load, server error, or no answer at all
        return status == "429" or status.startswith("5") or not status[:1].isdigit()

    settled = max(args.ramp, signed_in[-1] if signed_in else 0.0)
    before = [c for c in stats.calls if c[0] < settled]
    after = [c for c in stats.calls if c[0] >= settled]
    after_api = sorted(c[1] for c in after if c[3])
    login_errors = login.get("errors", {})
    phases = {
        "sign_in_storm": {
            "until_second": round(settled, 1), "requests": len(before) + login.get("count", 0),
            "errors": sum(bad(c[2]) for c in before) + sum(login_errors.values()),
            "rate_limited_5xx_or_no_answer": sum(hard_failure(c[2]) for c in before)
            + sum(n for status, n in login_errors.items() if hard_failure(status))},
        "steady": {
            "seconds": round(max(0.0, elapsed - settled), 1), "requests": len(after),
            "errors": sum(bad(c[2]) for c in after),
            "rate_limited_5xx_or_no_answer": sum(hard_failure(c[2]) for c in after),
            "requests_per_second": round(len(after) / max(1.0, elapsed - settled), 2),
            "api_p50_ms": round(percentile(after_api, 0.50) * 1000, 1),
            "api_p95_ms": round(percentile(after_api, 0.95) * 1000, 1),
            "api_p99_ms": round(percentile(after_api, 0.99) * 1000, 1)},
    }
    passed = (hard == 0 and worst_p95 < 2000 and failed <= 0.01 * max(1, requests) and len(signed_in) == args.users
              and (login.get("p95_ms") or 0.0) < SIGN_IN_LIMIT_MS)
    return {
        "config": {"base_url": args.base_url, "users": args.users, "seconds": args.seconds, "think": args.think,
                   "ramp": args.ramp, "ip_mode": args.ip_mode, "support_share": args.support_share,
                   "page_share": args.page_share, "seed": args.seed},
        "elapsed_seconds": round(elapsed, 1),
        "roles": roles,
        "sign_in": {"signed_in": len(signed_in), "all_signed_in_after_s": round(signed_in[-1], 1) if signed_in else None,
                    "p50_ms": login.get("p50_ms"), "p95_ms": login.get("p95_ms"), "max_ms": login.get("max_ms"),
                    "errors": login.get("errors", {})},
        "totals": {"requests": requests, "failed": failed, "rate_limited_5xx_or_no_answer": hard,
                   "error_rate": round(failed / max(1, requests), 5),
                   "requests_per_second": round((requests - len(stats.timings.get("POST /auth/login", []))) / steady_seconds, 2),
                   "by_status": dict(sorted(totals.items())),
                   "api_p50_ms": round(percentile(api_values, 0.50) * 1000, 1),
                   "api_p95_ms": round(percentile(api_values, 0.95) * 1000, 1),
                   "api_p99_ms": round(percentile(api_values, 0.99) * 1000, 1),
                   "requests_during_ramp_not_timed": stats.ramp_requests},
        "phases": phases,
        "worst_p95": [{"request": name, "p95_ms": p95} for p95, name in worst],
        "endpoints": endpoints,
        "timeline": timeline,
        "notes": {k: v for k, v in stats.notes.items() if not k.startswith("role:")},
        "passed": passed,
    }


def report(summary: dict) -> None:
    config, totals, sign_in = summary["config"], summary["totals"], summary["sign_in"]
    print(f"{config['users']} people for {summary['elapsed_seconds']:.0f} s against {config['base_url']}"
          f" (think {config['think']} s, ramp-up {config['ramp']} s, {config['ip_mode']} address,"
          f" help desk {config['support_share']:.0%}, page loads {config['page_share']:.0%})")
    print("roles: " + ", ".join(f"{count} {role}" for role, count in sorted(summary["roles"].items())))
    print(f"sign-in: {sign_in['signed_in']}/{config['users']} signed in, the last after {sign_in['all_signed_in_after_s']} s;"
          f" p50 {sign_in['p50_ms']} ms, p95 {sign_in['p95_ms']} ms, max {sign_in['max_ms']} ms")
    print()
    print(f"{'request':44} {'count':>6} {'errors':>6} {'p50 ms':>8} {'p95 ms':>8} {'p99 ms':>8} {'max ms':>8} {'bytes':>8}")
    for name, e in summary["endpoints"].items():
        print(f"{name[:44]:44} {e['count']:6} {sum(e['errors'].values()):6} {e['p50_ms']:8.0f} {e['p95_ms']:8.0f}"
              f" {e['p99_ms']:8.0f} {e['max_ms']:8.0f} {e['mean_bytes']:8}")
    print()
    print(f"requests: {totals['requests']} ({totals['requests_per_second']}/s after the ramp-up);"
          f" API p50 {totals['api_p50_ms']} ms, p95 {totals['api_p95_ms']} ms, p99 {totals['api_p99_ms']} ms")
    print("by status: " + ", ".join(f"{status}: {count}" for status, count in totals["by_status"].items()))
    storm, steady = summary["phases"]["sign_in_storm"], summary["phases"]["steady"]
    print(f"sign-in storm (first {storm['until_second']} s): {storm['requests']} requests, {storm['errors']} errors;"
          f" steady work after it ({steady['seconds']} s): {steady['requests']} requests, {steady['errors']} errors,"
          f" {steady['requests_per_second']}/s, API p50 {steady['api_p50_ms']} ms, p95 {steady['api_p95_ms']} ms,"
          f" p99 {steady['api_p99_ms']} ms")
    errors = [(name, e["errors"]) for name, e in summary["endpoints"].items() if e["errors"]]
    if errors:
        print("errors by request:")
        for name, by_status in errors:
            print(f"  {name}: " + ", ".join(f"{count} x {status}" for status, count in sorted(by_status.items())))
    for note, count in summary["notes"].items():
        print(f"note: {note} ({count})")
    if summary["worst_p95"]:
        print("slowest (p95): " + "; ".join(f"{w['request']} {w['p95_ms']:.0f} ms" for w in summary["worst_p95"][:5]))
    # Pass: everyone signed in (95 % of them within 5 seconds), no 429, 5xx or lost request, at
    # most 1 % other errors, and every other request type's 95th percentile under 2 seconds.
    print("RESULT: " + ("pass" if summary["passed"] else "FAIL"))


def parse_args(argv: list[str] | None = None) -> argparse.Namespace:
    env = os.environ.get
    parser = argparse.ArgumentParser(description="Load test with a realistic mix of work (see the top of this file).")
    parser.add_argument("--base-url", default=env("BASE_URL", "https://planwise.test"))
    parser.add_argument("--users", type=int, default=int(env("LOAD_USERS", "30")))
    parser.add_argument("--seconds", type=int, default=int(env("LOAD_SECONDS", "60")))
    parser.add_argument("--think", type=float, default=float(env("LOAD_THINK", "20")))
    parser.add_argument("--ramp", type=float, default=float(env("LOAD_RAMP", "30")))
    parser.add_argument("--ip-mode", choices=["shared", "distinct"], default=env("LOAD_IP_MODE", "shared"))
    parser.add_argument("--support-share", type=float, default=float(env("LOAD_SUPPORT_SHARE", "0.2")))
    parser.add_argument("--page-share", type=float, default=float(env("LOAD_PAGE_SHARE", "0.3")))
    parser.add_argument("--json", default=env("LOAD_JSON", ""))
    parser.add_argument("--seed", type=int, default=int(env("LOAD_SEED", "1")))
    # One account per person (cli seed-load): the write limit is per person.
    parser.add_argument("--email", default=env("LOAD_EMAIL", "load-{n:02d}@example.com"))
    parser.add_argument("--password", default=env("LOAD_PASSWORD", "e2e password 123"))
    args = parser.parse_args(argv)
    args.base_url = args.base_url.rstrip("/")
    args.ramp = max(0.0, min(args.ramp, args.seconds / 2))
    return args


def main(argv: list[str] | None = None) -> int:
    args = parse_args(argv)
    started = time.time()
    stop_at = started + args.seconds
    stats = Stats(started, started + args.ramp)
    threading.stack_size(256 * 1024)
    threads = []
    for number in range(1, args.users + 1):
        person = Person(number, args, stats, random.Random(args.seed * 1_000_003 + number))
        start_at = started + args.ramp * (number - 1) / max(1, args.users)
        threads.append(threading.Thread(target=person.run, args=(start_at, stop_at), daemon=True))
    for thread in threads:
        thread.start()
    for thread in threads:
        thread.join(timeout=max(1.0, stop_at + 90 - time.time()))
    summary = summarise(args, stats, time.time() - started)
    report(summary)
    if args.json:
        try:
            with open(args.json, "w", encoding="utf-8") as handle:
                json.dump(summary, handle, indent=1)
            print(f"summary written to {args.json}")
        except OSError as exc:  # the result above still stands
            print(f"could not write {args.json}: {exc}")
    return 0 if summary["passed"] else 1


if __name__ == "__main__":
    sys.exit(main())
