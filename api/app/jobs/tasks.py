"""Periodic tasks. Each one runs at most once per period, recorded in job_runs."""

from __future__ import annotations

from collections.abc import Callable
from dataclasses import dataclass
from datetime import datetime, time
from typing import Any

from sqlalchemy import text
from sqlalchemy.orm import Session

from app.config import Settings

JOB_RUNS_RETENTION_DAYS = 90

PeriodFn = Callable[[datetime], str | None]
TaskFn = Callable[[Session, Settings], dict[str, Any]]


@dataclass(frozen=True)
class PeriodicTask:
    name: str
    period: PeriodFn  # local time -> period key when due, else None
    run: TaskFn


def daily_at(hour: int, minute: int = 0) -> PeriodFn:
    """Due once per local day, any time after hour:minute (so missed runs catch up)."""
    start = time(hour, minute)

    def period(now_local: datetime) -> str | None:
        if now_local.time() >= start:
            return now_local.date().isoformat()
        return None

    return period


def prune_job_runs(session: Session, _settings: Settings) -> dict[str, Any]:
    result = session.execute(
        text("DELETE FROM job_runs WHERE finished_at < now() - make_interval(days => :days)"),
        {"days": JOB_RUNS_RETENTION_DAYS},
    )
    return {"deleted": result.rowcount}


TASKS: tuple[PeriodicTask, ...] = (PeriodicTask("prune_job_runs", daily_at(3, 30), prune_job_runs),)
