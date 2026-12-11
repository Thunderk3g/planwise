"""Worker entry point: `python -m app.jobs.worker`.

One RQ SimpleWorker (jobs run in this process: no fork, so database connections are
never shared across processes) plus a ticker thread that queues `tick` every 60 s.
Postgres records what is due (job_runs); Valkey only wakes the worker (D1, D2).
"""

from __future__ import annotations

import logging
import threading
import time
from collections.abc import Callable
from datetime import timedelta

from redis import Redis
from rq import Queue, SimpleWorker
from rq.exceptions import DuplicateJobError, NoSuchJobError
from rq.job import Job, JobStatus

from app.config import WORKER_CONNECTIONS, Settings, get_settings
from app.db import Database
from app.jobs import meetings, runner
from app.logging import configure_logging

logger = logging.getLogger("planwise.worker")

QUEUE_NAME = "default"
TICK_JOB_ID = "planwise-tick"
TICK_INTERVAL_SECONDS = 60
MEETINGS_JOB_ID = "planwise-meetings"
MEETINGS_INTERVAL_SECONDS = 15
FAILURE_TTL = int(timedelta(days=7).total_seconds())
_FINAL_STATES = {JobStatus.FINISHED, JobStatus.FAILED, JobStatus.STOPPED, JobStatus.CANCELED}


def enqueue_once(queue: Queue, func: Callable[[], None], job_id: str, timeout: int) -> bool:
    """Queue one run of `func` unless one is already waiting or running. True if queued."""
    for _ in range(2):
        try:
            queue.enqueue(
                func,
                job_id=job_id,
                unique=True,
                result_ttl=0,
                failure_ttl=FAILURE_TTL,
                job_timeout=timeout,
            )
            return True
        except DuplicateJobError:
            try:
                job = Job.fetch(job_id, connection=queue.connection)
            except NoSuchJobError:
                continue  # expired between the two calls; try again
            if job.get_status(refresh=True) in _FINAL_STATES:
                job.delete()
                continue
            return False
    return False


def enqueue_tick(queue: Queue) -> bool:
    return enqueue_once(queue, runner.tick, TICK_JOB_ID, 600)


def enqueue_meetings(queue: Queue) -> bool:
    """A short run of meeting work (app/jobs/meetings.py). With no meeting waiting it is
    one query. The timeout covers converting a three-hour recording."""
    return enqueue_once(queue, meetings.work, MEETINGS_JOB_ID, 1500)


def ticker_loop(
    queue: Queue,
    stop: threading.Event,
    interval: float = TICK_INTERVAL_SECONDS,
    meetings_interval: float = MEETINGS_INTERVAL_SECONDS,
) -> None:
    """Queues a tick every `interval` seconds and meeting work every `meetings_interval`."""
    next_tick = 0.0
    while not stop.is_set():
        now = time.monotonic()
        try:
            if now >= next_tick:
                next_tick = now + interval
                enqueue_tick(queue)
            enqueue_meetings(queue)
        except Exception:
            logger.exception("could not queue work")
        stop.wait(min(interval, meetings_interval))


def run(settings: Settings) -> None:
    connection = Redis.from_url(settings.valkey_url)
    queue = Queue(QUEUE_NAME, connection=connection)
    # Exactly this many connections, whatever the API's pool settings are: the connection
    # budget counts on it (config.py). Jobs run one at a time and use two at most.
    runner.set_worker_database(Database(settings, pool_size=WORKER_CONNECTIONS, max_overflow=0))

    stop = threading.Event()
    ticker = threading.Thread(target=ticker_loop, args=(queue, stop), name="ticker", daemon=True)
    ticker.start()
    try:
        SimpleWorker([queue], connection=connection).work(
            with_scheduler=False, logging_level=settings.log_level
        )
    finally:
        stop.set()


def main() -> None:  # pragma: no cover - process entry point, exercised by the compose stack
    settings = get_settings()
    configure_logging(settings.log_level)
    logger.info("worker starting", extra={"version": settings.planwise_version})
    run(settings)


if __name__ == "__main__":  # pragma: no cover
    main()
