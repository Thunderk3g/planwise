"""Worker tasks for notifications (architecture.md 6.1, 6.2, 9.6).

- sweep_email (every tick): sends `pending` notifications, claimed with
  FOR UPDATE SKIP LOCKED, in batches of 50 until none are due (at most 500 a tick).
  Retries after 1 min, 5 min, 30 min, 2 h and 12 h, then `failed`.
  A login or connection error stops the sweep and records one health result.
- send_digests (daily, 08:00 local): one email per person listing their `digest` rows.
  Each person's rows are settled as soon as their email is sent or refused, so one bad
  address or a retry after a lost connection never sends anyone the summary twice.
- due_soon (daily): one reminder per issue per due date, for items due within 2 days.
- watch_status (hourly): a bell notification (and email) to global Admins when a status
  check changes to warn or critical, at most once per check per day.

Every send re-checks that the recipient is active and can still see the project (or raised
the ticket the notification is about).
"""

from __future__ import annotations

import json
import logging
import smtplib
import time
import uuid
from collections import defaultdict
from datetime import datetime, timedelta
from typing import Any

from sqlalchemy import and_, select, text, update
from sqlalchemy.orm import Session

from app.config import Settings
from app.core.mail import MailConnectionError, Mailer, build_message
from app.db import Database
from app.models import (
    Issue,
    Notification,
    NotificationPref,
    Project,
    ProjectMember,
    Status,
    Ticket,
    User,
)
from app.services.common import utcnow
from app.services.notifications import describe, link_for
from app.services.notify import notify

logger = logging.getLogger("planwise.email")

RETRY_DELAYS = (60, 300, 1800, 7200, 43200)
BATCH = 50
# One tick sends batches until nothing is due, within these limits. One batch a minute
# (3,000 emails an hour) falls behind when a reminder goes to a large project.
MAX_BATCHES = 10
SWEEP_SECONDS = 40
DUE_SOON_DAYS = 2


def _record_health(session: Session, ok: bool, error: str | None, detail: dict[str, Any]) -> None:
    session.execute(
        text(
            """
            INSERT INTO job_runs (job, period_key, status, finished_at, detail, error)
            VALUES ('email_health', 'latest', :status, now(), CAST(:detail AS jsonb), :error)
            ON CONFLICT (job, period_key) DO UPDATE
               SET status = EXCLUDED.status, finished_at = now(),
                   detail = EXCLUDED.detail, error = EXCLUDED.error
            """
        ),
        {"status": "ok" if ok else "failed", "detail": json.dumps(detail), "error": error},
    )


def _can_see(
    session: Session, user: User, project_id: uuid.UUID | None, issue_id: uuid.UUID | None
) -> bool:
    """Active, and a member of the project (or a global Admin), or the ticket's requester."""
    if not user.is_active:
        return False
    if project_id is None or user.is_admin:
        return True
    if session.get(ProjectMember, (project_id, user.id)) is not None:
        return True
    return (
        issue_id is not None
        and session.scalar(
            select(Ticket.issue_id).where(
                Ticket.issue_id == issue_id, Ticket.requester_id == user.id
            )
        )
        is not None
    )


_is_digest = Notification.email_state == "digest"


def _still_wanted(pref: NotificationPref | None) -> bool:
    return pref is None or pref.email_mode != "off"


def _email_for(
    settings: Settings, item: Notification, recipient_is_requester: bool = False
) -> tuple[str, str]:
    sentence = describe(item.kind, item.payload)
    key = item.payload.get("issue_key")
    title = item.payload.get("issue_title")
    if title is None:
        title = item.payload.get("title", "")
    subject = f"[Planwise] {sentence}" if not key else f"[Planwise] {key}: {title}"
    url = f"{settings.public_url}{link_for(item.kind, item.payload, recipient_is_requester)}"
    body = f"{sentence}\n\nOpen it in Planwise:\n{url}"
    return subject[:200], body


def sweep_email(db: Database, settings: Settings, now: datetime | None = None) -> dict[str, Any]:
    if not settings.smtp_configured:
        return {"sent": 0, "skipped": "smtp not configured"}
    now = now or utcnow()
    deadline = time.monotonic() + SWEEP_SECONDS
    totals: dict[str, Any] = {"sent": 0}
    for _ in range(MAX_BATCHES):
        batch = _sweep_batch(db, settings, now)
        more = batch.pop("more", False)
        for name, value in batch.items():
            totals[name] = totals.get(name, 0) + value if isinstance(value, int) else value
        if not more or time.monotonic() >= deadline:
            break
    return totals


def _sweep_batch(db: Database, settings: Settings, now: datetime) -> dict[str, Any]:
    """One batch in one transaction. `more` says a full batch went through, so there may be
    further rows due."""
    sent = failed = retried = dropped = 0
    more = False
    with db.session() as session, session.begin():
        rows = session.scalars(
            select(Notification)
            .where(Notification.email_state == "pending", Notification.next_attempt_at <= now)
            .order_by(Notification.next_attempt_at)
            .limit(BATCH)
            .with_for_update(skip_locked=True)
        ).all()
        if not rows:
            return {"sent": 0}
        try:
            mailer = Mailer(settings).__enter__()
        except MailConnectionError as exc:
            logger.error("smtp unavailable", extra={"error": str(exc)[:300]})
            _record_health(session, False, str(exc)[:500], {"pending": len(rows)})
            return {"sent": 0, "error": "connection"}
        try:
            for item in rows:
                user = session.get(User, item.user_id)
                pref = session.get(NotificationPref, item.user_id)
                if (
                    user is None
                    or not _can_see(session, user, item.project_id, item.issue_id)
                    or not _still_wanted(pref)
                ):
                    item.email_state = "skipped"
                    dropped += 1
                    continue
                subject, body = _email_for(settings, item, user.is_requester)
                try:
                    mailer.send(
                        build_message(
                            settings, user.email, subject, body, message_id=f"n-{item.id}"
                        )
                    )
                except (smtplib.SMTPServerDisconnected, smtplib.SMTPConnectError) as exc:
                    _record_health(session, False, str(exc)[:500], {})
                    logger.error("smtp connection lost", extra={"error": str(exc)[:300]})
                    break
                except (smtplib.SMTPException, OSError) as exc:
                    item.email_attempts += 1
                    item.last_error = str(exc)[:500]
                    if item.email_attempts > len(RETRY_DELAYS):
                        item.email_state = "failed"
                        failed += 1
                    else:
                        item.next_attempt_at = now + timedelta(
                            seconds=RETRY_DELAYS[item.email_attempts - 1]
                        )
                        retried += 1
                    continue
                item.email_state = "sent"
                item.sent_at = now
                item.last_error = None
                sent += 1
            else:
                _record_health(session, True, None, {"sent": sent})
                more = len(rows) == BATCH
        finally:
            mailer.__exit__(None, None, None)
    return {"sent": sent, "retried": retried, "failed": failed, "skipped": dropped, "more": more}


def send_digests(session: Session, settings: Settings) -> dict[str, Any]:
    """Once per local day (job_runs makes it run once even after downtime)."""
    if not settings.smtp_configured:
        session.execute(
            update(Notification)
            .where(Notification.email_state == "digest")
            .values(email_state="skipped")
        )
        return {"sent": 0, "skipped": "smtp not configured"}
    rows = session.scalars(
        select(Notification)
        .where(Notification.email_state == "digest")
        .order_by(Notification.created_at)
    ).all()
    by_user: dict[uuid.UUID, list[Notification]] = defaultdict(list)
    for item in rows:
        by_user[item.user_id].append(item)
    sent = refused = 0
    now = utcnow()
    engine = session.get_bind()

    def settle(items: list[Notification], state: str, error: str | None = None) -> None:
        """Recorded at once, in its own transaction: whatever happens to the rest of the
        run, these rows are never sent again."""
        if not items:
            return
        with Session(engine) as own, own.begin():
            own.execute(
                update(Notification)
                .where(Notification.id.in_([i.id for i in items]), _is_digest)
                .values(
                    email_state=state,
                    sent_at=now if state == "sent" else None,
                    last_error=error,
                )
            )

    try:
        with Mailer(settings) as mailer:
            for user_id, items in by_user.items():
                user = session.get(User, user_id)
                visible = [
                    i
                    for i in items
                    if user is not None and _can_see(session, user, i.project_id, i.issue_id)
                ]
                if (
                    user is None
                    or not visible
                    or not _still_wanted(session.get(NotificationPref, user_id))
                ):
                    settle(items, "skipped")
                    continue
                lines = [
                    f"- {describe(i.kind, i.payload)}\n"
                    f"  {settings.public_url}{link_for(i.kind, i.payload, user.is_requester)}"
                    for i in visible
                ]
                body = (
                    f"Hello {user.display_name},\n\nHere is what happened in Planwise:\n\n"
                    + "\n".join(lines)
                )
                try:
                    mailer.send(
                        build_message(
                            settings,
                            user.email,
                            f"[Planwise] Your daily summary ({len(visible)})",
                            body,
                            message_id=f"digest-{user_id}-{now:%Y%m%d}",
                        )
                    )
                except (smtplib.SMTPServerDisconnected, smtplib.SMTPConnectError) as exc:
                    # The job is tried again in a few minutes; people already sent to are
                    # settled, so they are not sent to twice.
                    raise MailConnectionError(f"{type(exc).__name__}: {exc}") from exc
                except smtplib.SMTPException as exc:
                    # This person's address or message was refused: go on with the others.
                    logger.warning(
                        "digest refused",
                        extra={"user_id": str(user_id), "error": str(exc)[:300]},
                    )
                    settle(items, "failed", str(exc)[:500])
                    refused += 1
                    continue
                except OSError as exc:  # a timeout or a broken socket (after SMTPException,
                    # which is itself an OSError)
                    raise MailConnectionError(f"{type(exc).__name__}: {exc}") from exc
                settle(visible, "sent")
                settle([i for i in items if i not in visible], "skipped")
                sent += 1
    except MailConnectionError as exc:
        with Session(engine) as own, own.begin():  # kept although this run is rolled back
            _record_health(own, False, str(exc)[:500], {})
        raise
    return {"sent": sent, "refused": refused, "notifications": len(rows)}


def due_soon(session: Session, settings: Settings) -> dict[str, Any]:
    today = utcnow().astimezone(settings.tz).date()
    rows = session.execute(
        select(Issue, Project)
        .join(Project, Project.id == Issue.project_id)
        .join(Status, and_(Status.id == Issue.status_id, Status.project_id == Issue.project_id))
        .where(
            Issue.deleted_at.is_(None),
            Issue.assignee_id.is_not(None),
            Issue.due_date >= today,
            Issue.due_date <= today + timedelta(days=DUE_SOON_DAYS),
            Status.category != "done",
            Project.is_archived.is_(False),
        )
    ).all()
    created = 0
    for issue, project in rows:
        label = (
            "today"
            if issue.due_date == today
            else "tomorrow"
            if issue.due_date == today + timedelta(days=1)
            else f"on {issue.due_date:%d %b}"
        )
        created += notify(
            session,
            settings,
            kind="due_soon",
            recipients=[issue.assignee_id],
            actor_id=None,
            project_id=project.id,
            issue_id=issue.id,
            payload={
                "issue_key": f"{project.key}-{issue.number}",
                "issue_title": issue.title,
                "due_label": label,
                "due_date": issue.due_date.isoformat(),
            },
            dedupe_key=f"due:{issue.id}:{issue.due_date.isoformat()}",
        )
    return {"reminders": created}


def watch_status(session: Session, settings: Settings) -> dict[str, Any]:
    from app.services.admin import status_checks

    checks = status_checks(session, settings)
    admins = list(
        session.scalars(select(User.id).where(User.is_admin.is_(True), User.is_active.is_(True)))
    )
    day = utcnow().astimezone(settings.tz).date().isoformat()
    alerts = 0
    for check in checks:
        if check["level"] == "ok":
            continue
        alerts += notify(
            session,
            settings,
            kind="admin_alert",
            recipients=admins,
            actor_id=None,
            project_id=None,
            issue_id=None,
            payload={
                "check": check["key"],
                "title": check["title"],
                "level": check["level"],
                "summary": check["summary"],
            },
            dedupe_key=f"alert:{check['key']}:{check['level']}:{day}",
        )
    return {"alerts": alerts}
