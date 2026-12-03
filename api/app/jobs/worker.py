"""Worker entry point: `python -m app.jobs.worker`.

One RQ SimpleWorker (jobs run in this process: no fork, so database connections are
never shared across processes) plus a ticker thread that queues `tick` every 60 s.
Postgres records what is due (job_runs); Valkey only wakes the worker (D1, D2).
"""

from __future__ import annotations

import logging
import threading
from datetime import timedelta

from redis import Redis
from rq import Queue, SimpleWorker
from rq.exceptions import DuplicateJobError, NoSuchJobError
from rq.job import Job, JobStatus

from app.config import Settings, get_settings
from app.db import Database
from app.jobs import runner
from app.logging import configure_logging

logger = logging.getLogger("planwise.worker")

QUEUE_NAME = "default"
TICK_JOB_ID = "planwise-tick"
TICK_INTERVAL_SECONDS = 60
FAILURE_TTL = int(timedelta(days=7).total_seconds())
_FINAL_STATES = {JobStatus.FINISHED, JobStatus.FAILED, JobStatus.STOPPED, JobStatus.CANCELED}


def enqueue_tick(queue: Queue) -> bool:
    """Queue one tick unless one is already waiting or running. Returns True if queued."""
    for _ in range(2):
        try:
            queue.enqueue(
                runner.tick,
                job_id=TICK_JOB_ID,
                unique=True,
                result_ttl=0,
                failure_ttl=FAILURE_TTL,
                job_timeout=600,
            )
            return True
        except DuplicateJobError:
            try:
                job = Job.fetch(TICK_JOB_ID, connection=queue.connection)
            except NoSuchJobError:
                continue  # expired between the two calls; try again
            if job.get_status(refresh=True) in _FINAL_STATES:
                job.delete()
                continue
            return False
    return False


def ticker_loop(
    queue: Queue, stop: threading.Event, interval: float = TICK_INTERVAL_SECONDS
) -> None:
    while not stop.is_set():
        try:
            enqueue_tick(queue)
        except Exception:
            logger.exception("could not queue tick")
        stop.wait(interval)


def run(settings: Settings) -> None:
    connection = Redis.from_url(settings.valkey_url)
    queue = Queue(QUEUE_NAME, connection=connection)
    runner.set_worker_database(Database(settings, pool_size=3))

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
