"""Load test (architecture.md 14, Phase 7): N people using Planwise at once, through Caddy.

Each simulated person signs in, then for DURATION seconds repeatedly opens the board,
My Work and an issue, and now and then changes a priority or adds a comment.
Run with scripts/load-test.sh (it can start a backup at the same time). Standard library only.
"""

from __future__ import annotations

import json
import os
import random
import ssl
import statistics
import sys
import threading
import time
import urllib.error
import urllib.request
from http.cookiejar import CookieJar

BASE = os.environ.get("BASE_URL", "https://planwise.test")
USERS = int(os.environ.get("LOAD_USERS", "30"))
DURATION = int(os.environ.get("LOAD_SECONDS", "60"))
# One account per person (dotnet Planwise.Api.dll cli seed-load): the write limit is per person.
EMAIL = os.environ.get("LOAD_EMAIL", "load-{n:02d}@example.com")
PASSWORD = os.environ.get("LOAD_PASSWORD", "e2e password 123")
PROJECT = os.environ.get("LOAD_PROJECT", "E2E")

CONTEXT = ssl.create_default_context()
CONTEXT.check_hostname = False
CONTEXT.verify_mode = ssl.CERT_NONE  # the test stack uses Caddy's internal CA

lock = threading.Lock()
timings: dict[str, list[float]] = {}
errors: list[str] = []


def record(name: str, seconds: float) -> None:
    with lock:
        timings.setdefault(name, []).append(seconds)


class Person:
    def __init__(self, number: int) -> None:
        self.email = EMAIL.format(n=number)
        self.opener = urllib.request.build_opener(
            urllib.request.HTTPCookieProcessor(CookieJar()), urllib.request.HTTPSHandler(context=CONTEXT)
        )
        self.csrf = ""

    def call(self, name: str, method: str, path: str, body: object | None = None) -> object:
        data = json.dumps(body).encode() if body is not None else None
        request = urllib.request.Request(BASE + "/api/v1" + path, data=data, method=method)
        request.add_header("Accept", "application/json")
        if data is not None:
            request.add_header("Content-Type", "application/json")
        if method != "GET":
            request.add_header("X-CSRF-Token", self.csrf)
        started = time.perf_counter()
        try:
            with self.opener.open(request, timeout=30) as response:
                payload = response.read()
        except urllib.error.HTTPError as exc:
            with lock:
                errors.append(f"{name}: {exc.code}")
            return None
        except OSError as exc:
            with lock:
                errors.append(f"{name}: {exc}")
            return None
        record(name, time.perf_counter() - started)
        return json.loads(payload) if payload else None

    def run(self, stop_at: float) -> None:
        me = self.call("login", "POST", "/auth/login", {"email": self.email, "password": PASSWORD})
        if not isinstance(me, dict):
            return
        self.csrf = me["csrf_token"]
        while time.time() < stop_at:
            board = self.call("board", "GET", f"/projects/{PROJECT}/board")
            self.call("my-work", "GET", "/my-work")
            issues = board.get("issues", []) if isinstance(board, dict) else []
            if issues:
                issue = random.choice(issues)
                self.call("issue", "GET", f"/issues/{issue['key']}")
                roll = random.random()
                if roll < 0.15:
                    self.call("patch", "PATCH", f"/issues/{issue['key']}", {"priority": random.randint(1, 5)})
                elif roll < 0.25:
                    self.call("comment", "POST", f"/issues/{issue['key']}/comments", {"body_md": "Load test comment"})
            time.sleep(random.uniform(0.5, 2.0))


def main() -> int:
    stop_at = time.time() + DURATION
    threads = [threading.Thread(target=Person(n).run, args=(stop_at,)) for n in range(1, USERS + 1)]
    for thread in threads:
        thread.start()
        time.sleep(0.05)
    for thread in threads:
        thread.join()
    print(f"{USERS} people for {DURATION} s against {BASE}")
    print(f"{'request':10} {'count':>6} {'p50 ms':>8} {'p95 ms':>8} {'max ms':>8}")
    worst_p95 = 0.0
    for name, values in sorted(timings.items()):
        values.sort()
        p95 = values[int(len(values) * 0.95) - 1] if len(values) > 1 else values[0]
        worst_p95 = max(worst_p95, p95)
        print(f"{name:10} {len(values):6} {statistics.median(values) * 1000:8.0f} {p95 * 1000:8.0f} {values[-1] * 1000:8.0f}")
    print(f"errors: {len(errors)}" + (f" (first: {errors[0]})" if errors else ""))
    # Pass: no errors and every request type's 95th percentile under 2 seconds.
    return 0 if not errors and worst_p95 < 2.0 else 1


if __name__ == "__main__":
    sys.exit(main())
