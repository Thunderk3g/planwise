"""Periodic tasks. Each one runs at most once per period, recorded in job_runs."""

from __future__ import annotations

from collections.abc import Callable
from dataclasses import dataclass
from datetime import UTC, datetime, time, timedelta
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
    # The five-minute calendar job would add 288 rows a day: keep a week of those.
    frequent = session.execute(
        text(
            "DELETE FROM job_runs WHERE job = 'calendar_reminders' "
            "AND finished_at < now() - interval '7 days'"
        )
    )
    return {"deleted": result.rowcount + frequent.rowcount}


def cleanup_auth(session: Session, _settings: Settings) -> dict[str, Any]:
    """Expired or used sessions and links (after 30 days) and old read notifications."""
    counts = {}
    for name, sql in (
        ("sessions", "DELETE FROM sessions WHERE coalesce(revoked_at, expires_at) < :cutoff"),
        (
            "invites",
            "DELETE FROM invites WHERE coalesce(accepted_at, revoked_at, expires_at) < :cutoff",
        ),
        (
            "password_resets",
            "DELETE FROM password_resets WHERE coalesce(used_at, expires_at) < :cutoff",
        ),
        ("notifications", "DELETE FROM notifications WHERE read_at < now() - interval '180 days'"),
    ):
        counts[name] = session.execute(
            text(sql), {"cutoff": datetime.now(UTC) - timedelta(days=30)}
        ).rowcount
    return counts


def sweep_uploads(session: Session, settings: Settings) -> dict[str, Any]:
    """Uploads never attached to an issue or comment within 24 hours (architecture.md 4.4)."""
    from app.services.attachments import sweep_staged

    return {"deleted": sweep_staged(session, settings)}


def hourly(now_local: datetime) -> str:
    return now_local.strftime("%Y-%m-%dT%H")


def every_5_minutes(now_local: datetime) -> str:
    return f"{now_local:%Y-%m-%dT%H}:{now_local.minute // 5 * 5:02d}"


def calendar_reminders(session: Session, settings: Settings) -> dict[str, Any]:
    """Calendar reminders whose time has come (F-03)."""
    from app.services.calendar_events import send_reminders

    return send_reminders(session, settings)


def email_digest(session: Session, settings: Settings) -> dict[str, Any]:
    from app.jobs.email import send_digests

    return send_digests(session, settings)


def due_soon_reminders(session: Session, settings: Settings) -> dict[str, Any]:
    from app.jobs.email import due_soon

    return due_soon(session, settings)


def status_alerts(session: Session, settings: Settings) -> dict[str, Any]:
    from app.jobs.email import watch_status

    return watch_status(session, settings)


def sla_alerts(session: Session, settings: Settings) -> dict[str, Any]:
    """Service desk tickets past an SLA target (docs/ticketing.md)."""
    from app.services.tickets import sla_breach_alerts

    return sla_breach_alerts(session, settings)


def sweep_meeting_audio(session: Session, settings: Settings) -> dict[str, Any]:
    """Recordings past the time an admin chose to keep them (docs/meetings.md)."""
    from app.jobs.meetings import sweep_audio

    return {"deleted": sweep_audio(session, settings)}


TASKS: tuple[PeriodicTask, ...] = (
    PeriodicTask("prune_job_runs", daily_at(3, 30), prune_job_runs),
    PeriodicTask("cleanup_auth", daily_at(3, 40), cleanup_auth),
    PeriodicTask("sweep_uploads", daily_at(3, 50), sweep_uploads),
    PeriodicTask("sweep_meeting_audio", daily_at(4, 0), sweep_meeting_audio),
    PeriodicTask("due_soon", daily_at(7, 0), due_soon_reminders),
    PeriodicTask("email_digest", daily_at(8, 0), email_digest),
    PeriodicTask("status_alerts", hourly, status_alerts),
    PeriodicTask("sla_breach_alerts", hourly, sla_alerts),
    PeriodicTask("calendar_reminders", every_5_minutes, calendar_reminders),
)
