"""Runs due periodic tasks. Safe to call any number of times: job_runs makes each
(task, period) run once, retries failures a few times, and reclaims runs left
'running' by a crashed worker."""

from __future__ import annotations

import json
import logging
from dataclasses import dataclass
from datetime import UTC, datetime
from pathlib import Path
from typing import Any

from sqlalchemy import text

from app.config import Settings, get_settings
from app.db import Database
from app.jobs.tasks import TASKS, PeriodicTask

logger = logging.getLogger("planwise.jobs")

MAX_ATTEMPTS = 3
RETRY_AFTER_SECONDS = 300
STALE_AFTER_SECONDS = 1800

_CLAIM_SQL = text(
    """
    INSERT INTO job_runs (job, period_key, status, attempts, started_at)
    VALUES (:job, :period_key, 'running', 1, now())
    ON CONFLICT (job, period_key) DO UPDATE
       SET status = 'running', attempts = job_runs.attempts + 1,
           started_at = now(), finished_at = NULL, error = NULL
     WHERE (job_runs.status = 'failed'
            AND job_runs.attempts < :max_attempts
            AND job_runs.finished_at < now() - make_interval(secs => :retry_after))
        OR (job_runs.status = 'running'
            AND job_runs.started_at < now() - make_interval(secs => :stale_after))
    RETURNING id
    """
)

_FINISH_SQL = text(
    """
    UPDATE job_runs
       SET status = :status, finished_at = now(), detail = CAST(:detail AS jsonb), error = :error
     WHERE id = :id
    """
)


@dataclass(frozen=True)
class TaskResult:
    name: str
    period_key: str
    status: str
    detail: dict[str, Any]


def claim(db: Database, job: str, period_key: str) -> Any | None:
    with db.session() as session, session.begin():
        return session.execute(
            _CLAIM_SQL,
            {
                "job": job,
                "period_key": period_key,
                "max_attempts": MAX_ATTEMPTS,
                "retry_after": RETRY_AFTER_SECONDS,
                "stale_after": STALE_AFTER_SECONDS,
            },
        ).scalar_one_or_none()


def _finish(
    db: Database, run_id: Any, status: str, detail: dict[str, Any], error: str | None
) -> None:
    with db.session() as session, session.begin():
        session.execute(
            _FINISH_SQL,
            {
                "id": run_id,
                "status": status,
                "detail": json.dumps(detail, default=str),
                "error": error,
            },
        )


def run_due_tasks(
    db: Database,
    settings: Settings,
    *,
    now: datetime | None = None,
    tasks: tuple[PeriodicTask, ...] = TASKS,
) -> list[TaskResult]:
    now_local = (now or datetime.now(UTC)).astimezone(settings.tz)
    results: list[TaskResult] = []
    for task in tasks:
        period_key = task.period(now_local)
        if period_key is None:
            continue
        run_id = claim(db, task.name, period_key)
        if run_id is None:
            continue
        try:
            with db.session() as session, session.begin():
                detail = task.run(session, settings)
        except Exception as exc:
            logger.exception(
                "periodic task failed", extra={"task": task.name, "period": period_key}
            )
            _finish(db, run_id, "failed", {}, f"{type(exc).__name__}: {exc}"[:2000])
            results.append(TaskResult(task.name, period_key, "failed", {}))
            continue
        _finish(db, run_id, "ok", detail, None)
        logger.info("periodic task done", extra={"task": task.name, "period": period_key, **detail})
        results.append(TaskResult(task.name, period_key, "ok", detail))
    return results


def write_heartbeat(path: str) -> None:
    Path(path).write_text(datetime.now(UTC).isoformat(), encoding="utf-8")


# The worker process sets this once at start-up (SimpleWorker runs jobs in-process).
_worker_db: Database | None = None


def set_worker_database(db: Database) -> None:
    global _worker_db
    _worker_db = db


def worker_database(settings: Settings) -> Database:
    db = _worker_db
    if db is None:
        db = Database(settings, pool_size=2)
        set_worker_database(db)
    return db


def tick() -> None:
    """RQ job queued by the worker's ticker thread every 60 seconds."""
    settings = get_settings()
    db = worker_database(settings)
    try:
        # Every tick, outside job_runs: claiming rows makes it safe to run twice.
        from app.jobs.email import sweep_email

        sweep_email(db, settings)
    except Exception:
        logger.exception("email sweep failed")
    run_due_tasks(db, settings)
    record_heartbeat(db)
    write_heartbeat(settings.worker_heartbeat_file)


_HEARTBEAT_SQL = text(
    """
    INSERT INTO job_runs (job, period_key, status, finished_at)
    VALUES ('worker', 'heartbeat', 'ok', now())
    ON CONFLICT (job, period_key) DO UPDATE SET finished_at = now(), status = 'ok'
    """
)


def record_heartbeat(db: Database) -> None:
    """Lets the API's status page see the worker (architecture.md 9.6)."""
    with db.session() as session, session.begin():
        session.execute(_HEARTBEAT_SQL)
