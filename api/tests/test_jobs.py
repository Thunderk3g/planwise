from __future__ import annotations

import threading
from datetime import UTC, datetime
from pathlib import Path
from typing import Any

import pytest
from redis import Redis
from rq import Queue, SimpleWorker
from rq.job import Job
from sqlalchemy import text
from sqlalchemy.orm import Session

from app.config import Settings
from app.db import Database
from app.jobs import runner, worker
from app.jobs.healthcheck import is_healthy
from app.jobs.tasks import PeriodicTask, daily_at, prune_job_runs

# 04:00 in Kathmandu (UTC+05:45), after the 03:30 daily slot.
AFTER_SLOT = datetime(2026, 12, 1, 22, 15, tzinfo=UTC)
BEFORE_SLOT = datetime(2026, 12, 1, 21, 0, tzinfo=UTC)  # 02:45 local, 2 Dec


def _rows(db: Database) -> list[Any]:
    with db.session() as session:
        return list(
            session.execute(
                text("SELECT job, period_key, status, attempts, error FROM job_runs ORDER BY job")
            )
        )


def _counting_task(calls: list[str], fail: bool = False) -> PeriodicTask:
    def run(_session: Session, _settings: Settings) -> dict[str, Any]:
        calls.append("run")
        if fail:
            raise ValueError("boom")
        return {"done": True}

    return PeriodicTask("test_task", daily_at(3, 30), run)


def test_daily_at_period() -> None:
    period = daily_at(3, 30)
    assert period(datetime(2026, 12, 2, 3, 29)) is None
    assert period(datetime(2026, 12, 2, 3, 30)) == "2026-12-02"
    assert period(datetime(2026, 12, 2, 23, 59)) == "2026-12-02"


def test_task_runs_once_per_period(database: Database, settings: Settings) -> None:
    calls: list[str] = []
    task = _counting_task(calls)
    first = runner.run_due_tasks(database, settings, now=AFTER_SLOT, tasks=(task,))
    second = runner.run_due_tasks(database, settings, now=AFTER_SLOT, tasks=(task,))
    assert [r.status for r in first] == ["ok"]
    assert second == []
    assert calls == ["run"]
    assert _rows(database) == [("test_task", "2026-12-02", "ok", 1, None)]


def test_task_not_due_before_slot(database: Database, settings: Settings) -> None:
    calls: list[str] = []
    assert (
        runner.run_due_tasks(database, settings, now=BEFORE_SLOT, tasks=(_counting_task(calls),))
        == []
    )
    assert calls == []


def test_failed_task_is_retried_later_then_gives_up(database: Database, settings: Settings) -> None:
    calls: list[str] = []
    task = _counting_task(calls, fail=True)
    assert (
        runner.run_due_tasks(database, settings, now=AFTER_SLOT, tasks=(task,))[0].status
        == "failed"
    )
    # Too soon to retry.
    assert runner.run_due_tasks(database, settings, now=AFTER_SLOT, tasks=(task,)) == []
    for _ in range(runner.MAX_ATTEMPTS + 1):
        with database.session() as session, session.begin():
            session.execute(text("UPDATE job_runs SET finished_at = now() - interval '1 hour'"))
        runner.run_due_tasks(database, settings, now=AFTER_SLOT, tasks=(task,))
    assert len(calls) == runner.MAX_ATTEMPTS
    row = _rows(database)[0]
    assert row.status == "failed"
    assert row.attempts == runner.MAX_ATTEMPTS
    assert row.error == "ValueError: boom"


def test_stale_running_task_is_reclaimed(database: Database, settings: Settings) -> None:
    with database.session() as session, session.begin():
        session.execute(
            text(
                "INSERT INTO job_runs (job, period_key, status, started_at) "
                "VALUES ('test_task', '2026-12-02', 'running', now() - interval '2 hours')"
            )
        )
    calls: list[str] = []
    results = runner.run_due_tasks(
        database, settings, now=AFTER_SLOT, tasks=(_counting_task(calls),)
    )
    assert [r.status for r in results] == ["ok"]
    assert _rows(database)[0].attempts == 2


def test_prune_job_runs(database: Database, settings: Settings) -> None:
    with database.session() as session, session.begin():
        session.execute(
            text(
                "INSERT INTO job_runs (job, period_key, status, finished_at) VALUES "
                "('old', 'a', 'ok', now() - interval '91 days'), ('new', 'b', 'ok', now())"
            )
        )
    with database.session() as session, session.begin():
        assert prune_job_runs(session, settings) == {"deleted": 1}
    assert [r.job for r in _rows(database)] == ["new"]


def test_tick_runs_tasks_and_writes_heartbeat(
    database: Database, settings: Settings, tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    heartbeat = tmp_path / "heartbeat"
    monkeypatch.setattr(
        runner,
        "get_settings",
        lambda: settings.model_copy(update={"worker_heartbeat_file": str(heartbeat)}),
    )
    runner.set_worker_database(database)
    runner.tick()
    assert is_healthy(str(heartbeat))
    assert not is_healthy(str(heartbeat), now=heartbeat.stat().st_mtime + 301)
    assert not is_healthy(str(tmp_path / "missing"))


def test_enqueue_tick_is_unique(valkey: Redis) -> None:
    queue = Queue(worker.QUEUE_NAME, connection=valkey)
    assert worker.enqueue_tick(queue) is True
    assert worker.enqueue_tick(queue) is False
    assert queue.count == 1


def test_enqueue_tick_replaces_failed_job(valkey: Redis) -> None:
    queue = Queue(worker.QUEUE_NAME, connection=valkey)
    assert worker.enqueue_tick(queue) is True
    job = Job.fetch(worker.TICK_JOB_ID, connection=valkey)
    queue.remove(job)
    job.set_status("failed")
    assert worker.enqueue_tick(queue) is True
    assert queue.count == 1


def test_worker_processes_tick_end_to_end(
    valkey: Redis,
    database: Database,
    settings: Settings,
    tmp_path: Path,
    monkeypatch: pytest.MonkeyPatch,
) -> None:
    heartbeat = tmp_path / "heartbeat"
    monkeypatch.setattr(
        runner,
        "get_settings",
        lambda: settings.model_copy(update={"worker_heartbeat_file": str(heartbeat)}),
    )
    runner.set_worker_database(database)
    queue = Queue(worker.QUEUE_NAME, connection=valkey)
    stop = threading.Event()
    ticker = threading.Thread(target=worker.ticker_loop, args=(queue, stop, 0.05), daemon=True)
    ticker.start()
    try:
        assert SimpleWorker([queue], connection=valkey).work(burst=True) is True
    finally:
        stop.set()
        ticker.join(timeout=2)
    assert heartbeat.exists()
