"""The bell, email states, the sweep, retries, digests, reminders and admin alerts (6.2),
plus ticket notifications for requesters (docs/ticketing.md)."""

from __future__ import annotations

import smtplib
from datetime import UTC, datetime, timedelta
from typing import Any, ClassVar

import pytest
from fastapi import FastAPI
from sqlalchemy import select, text, update
from sqlalchemy.orm import Session

from app.db import Database
from app.jobs import email as jobs
from app.main import create_app
from app.models import Issue, Notification, NotificationPref, Project, ProjectMember, Ticket, User
from app.services.notifications import describe, link_for
from app.services.notify import notify
from tests.conftest import make_settings
from tests.helpers import make_project, make_user, signed_in, statuses

SMTP = {"smtp_host": "smtp.example.com", "smtp_from": "planwise@example.com"}


class FakeSMTP:
    """Stands in for smtplib.SMTP; records what would have been sent."""

    sent: ClassVar[list[Any]] = []
    fail_for: ClassVar[set[str]] = set()
    refuse_connection = False

    def __init__(self, host: str, port: int, timeout: float = 0) -> None:
        if FakeSMTP.refuse_connection:
            raise ConnectionRefusedError("connection refused")

    def starttls(self, context: Any = None) -> None:
        pass

    def login(self, user: str, password: str) -> None:
        pass

    def send_message(self, message: Any) -> None:
        if message["To"] in FakeSMTP.fail_for:
            raise smtplib.SMTPRecipientsRefused({message["To"]: (550, b"no such user")})
        FakeSMTP.sent.append(message)

    def quit(self) -> None:
        pass


@pytest.fixture
def fake_smtp(monkeypatch: pytest.MonkeyPatch) -> type[FakeSMTP]:
    FakeSMTP.sent = []
    FakeSMTP.fail_for = set()
    FakeSMTP.refuse_connection = False
    monkeypatch.setattr("app.core.mail.smtplib.SMTP", FakeSMTP)
    return FakeSMTP


@pytest.fixture
def mail_settings():
    return make_settings(**SMTP)


@pytest.fixture
def mail_app(mail_settings) -> FastAPI:
    return create_app(mail_settings)


def _world(app: FastAPI, db: Session):
    asha = make_user(db, "asha@example.com", "Asha")
    bikash = make_user(db, "bikash@example.com", "Bikash")
    project = make_project(db, "MKT", {asha: "member", bikash: "member"})
    return asha, bikash, project, signed_in(app, asha), signed_in(app, bikash)


def test_the_bell_lists_counts_and_marks_read(app: FastAPI, db: Session) -> None:
    _asha, bikash, _project, asha_api, bikash_api = _world(app, db)
    issue = asha_api.post(
        "/projects/MKT/issues", json={"title": "Flyer", "assignee_id": str(bikash.id)}
    ).json()
    assert bikash_api.get("/notifications/unread-count").json() == {"unread": 1}
    items = bikash_api.get("/notifications").json()["items"]
    assert items[0]["text"] == f"Asha assigned you {issue['key']}: Flyer"
    assert items[0]["link"] == f"/i/{issue['key']}"
    assert bikash_api.post(f"/notifications/{items[0]['id']}/read").json()["read_at"]
    assert bikash_api.get("/notifications/unread-count").json() == {"unread": 0}
    # Someone else's notification is not found.
    assert asha_api.post(f"/notifications/{items[0]['id']}/read").status_code == 404
    asha_api.patch(f"/issues/{issue['key']}", json={"priority": 1})
    asha_api.post(f"/issues/{issue['key']}/comments", json={"body_md": "hi"})
    assert bikash_api.post("/notifications/read-all").json()["marked"] == 1


def test_removed_members_stop_seeing_notifications(app: FastAPI, db: Session) -> None:
    _asha, bikash, project, asha_api, bikash_api = _world(app, db)
    asha_api.post("/projects/MKT/issues", json={"title": "x", "assignee_id": str(bikash.id)})
    db.query(ProjectMember).filter_by(project_id=project.id, user_id=bikash.id).delete()
    db.commit()
    assert bikash_api.get("/notifications").json()["items"] == []
    assert bikash_api.get("/notifications/unread-count").json() == {"unread": 0}


def test_email_state_follows_preferences(mail_app: FastAPI, db: Session) -> None:
    _asha, bikash, _project, asha_api, _ = _world(mail_app, db)
    db.execute(
        update(NotificationPref)
        .where(NotificationPref.user_id == bikash.id)
        .values(email_mode="daily")
    )
    db.commit()
    issue = asha_api.post(
        "/projects/MKT/issues", json={"title": "x", "assignee_id": str(bikash.id)}
    ).json()
    asha_api.post(f"/issues/{issue['key']}/comments", json={"body_md": f"@[B](user:{bikash.id})"})
    states = {n.kind: n.email_state for n in db.scalars(select(Notification))}
    assert states == {"assigned": "digest", "mentioned": "pending"}  # mentions go out at once
    db.execute(
        update(NotificationPref)
        .where(NotificationPref.user_id == bikash.id)
        .values(email_mode="off")
    )
    db.commit()
    asha_api.patch(f"/issues/{issue['key']}", json={"assignee_id": None})
    asha_api.patch(f"/issues/{issue['key']}", json={"assignee_id": str(bikash.id)})
    newest = db.scalars(select(Notification).order_by(Notification.created_at.desc())).first()
    assert newest is not None and newest.email_state == "skipped"


def test_sweep_sends_and_retries(mail_app: FastAPI, mail_settings, db: Session, fake_smtp) -> None:
    _asha, bikash, _project, asha_api, _ = _world(mail_app, db)
    issue = asha_api.post(
        "/projects/MKT/issues", json={"title": "Flyer", "assignee_id": str(bikash.id)}
    ).json()
    database = Database(mail_settings)
    try:
        result = jobs.sweep_email(database, mail_settings)
        assert result["sent"] == 1
        message = fake_smtp.sent[0]
        assert message["To"] == "bikash@example.com"
        assert issue["key"] in message["Subject"]
        assert message["Message-ID"].startswith("<n-")
        body = message.get_content()
        assert "/i/" + issue["key"] in body and "Flyer" in body
        row = db.scalar(select(Notification))
        db.refresh(row)
        assert row.email_state == "sent" and row.sent_at  # type: ignore[union-attr]

        # A refused recipient is retried later, then marked failed.
        fake_smtp.fail_for = {"bikash@example.com"}
        asha_api.patch(f"/issues/{issue['key']}", json={"assignee_id": None})
        asha_api.patch(f"/issues/{issue['key']}", json={"assignee_id": str(bikash.id)})
        now = datetime.now(UTC)
        for attempt in range(6):
            jobs.sweep_email(database, mail_settings, now=now + timedelta(days=attempt))
        failed = db.scalars(select(Notification).where(Notification.email_state == "failed")).all()
        assert len(failed) == 1 and failed[0].email_attempts == 6
    finally:
        database.dispose()


def test_connection_errors_stop_the_batch_and_show_on_the_status_page(
    mail_app: FastAPI, mail_settings, db: Session, fake_smtp
) -> None:
    _asha, bikash, _project, asha_api, _ = _world(mail_app, db)
    asha_api.post("/projects/MKT/issues", json={"title": "x", "assignee_id": str(bikash.id)})
    fake_smtp.refuse_connection = True
    database = Database(mail_settings)
    try:
        assert jobs.sweep_email(database, mail_settings)["error"] == "connection"
    finally:
        database.dispose()
    row = db.scalar(select(Notification))
    assert row is not None and row.email_state == "pending" and row.email_attempts == 0
    admin = make_user(db, "admin@example.com", is_admin=True)
    checks = {c["key"]: c for c in signed_in(mail_app, admin).get("/admin/status").json()["checks"]}
    assert checks["email"]["level"] == "critical"


def test_sweep_skips_people_who_can_no_longer_see_the_project(
    mail_app: FastAPI, mail_settings, db: Session, fake_smtp
) -> None:
    _asha, bikash, project, asha_api, _ = _world(mail_app, db)
    asha_api.post("/projects/MKT/issues", json={"title": "x", "assignee_id": str(bikash.id)})
    db.query(ProjectMember).filter_by(project_id=project.id, user_id=bikash.id).delete()
    db.commit()
    database = Database(mail_settings)
    try:
        assert jobs.sweep_email(database, mail_settings)["skipped"] == 1
    finally:
        database.dispose()
    assert fake_smtp.sent == []


def test_daily_digest_runs_once_per_day(
    mail_app: FastAPI, mail_settings, db: Session, fake_smtp
) -> None:
    from app.jobs.runner import run_due_tasks
    from app.jobs.tasks import TASKS

    _asha, bikash, _project, asha_api, _ = _world(mail_app, db)
    db.execute(
        update(NotificationPref)
        .where(NotificationPref.user_id == bikash.id)
        .values(email_mode="daily")
    )
    db.commit()
    for title in ("One", "Two"):
        asha_api.post("/projects/MKT/issues", json={"title": title, "assignee_id": str(bikash.id)})
    database = Database(mail_settings)
    digest = tuple(t for t in TASKS if t.name == "email_digest")
    morning = datetime(2026, 12, 3, 3, 0, tzinfo=UTC)  # 08:45 in Kathmandu
    try:
        run_due_tasks(database, mail_settings, now=morning, tasks=digest)
        run_due_tasks(database, mail_settings, now=morning + timedelta(hours=2), tasks=digest)
    finally:
        database.dispose()
    assert len(fake_smtp.sent) == 1
    assert "daily summary (2)" in fake_smtp.sent[0]["Subject"]
    assert {n.email_state for n in db.scalars(select(Notification))} == {"sent"}


def test_one_tick_sends_every_batch_that_is_due(
    mail_app: FastAPI, mail_settings, db: Session, fake_smtp, monkeypatch: pytest.MonkeyPatch
) -> None:
    _asha, bikash, _project, asha_api, _ = _world(mail_app, db)
    for number in range(5):
        asha_api.post(
            "/projects/MKT/issues", json={"title": f"Task {number}", "assignee_id": str(bikash.id)}
        )
    monkeypatch.setattr(jobs, "BATCH", 2)
    database = Database(mail_settings)
    try:
        assert jobs.sweep_email(database, mail_settings)["sent"] == 5
        assert jobs.sweep_email(database, mail_settings) == {"sent": 0}
    finally:
        database.dispose()
    assert len(fake_smtp.sent) == 5


def _two_daily_readers(app: FastAPI, db: Session) -> None:
    """Asha and Bikash both get the daily summary and each has one thing in it."""
    _asha, bikash, _project, asha_api, bikash_api = _world(app, db)
    db.execute(update(NotificationPref).values(email_mode="daily"))
    db.commit()
    asha_api.post("/projects/MKT/issues", json={"title": "One", "assignee_id": str(bikash.id)})
    bikash_api.post(
        "/projects/MKT/issues", json={"title": "Two", "assignee_id": asha_api.user["id"]}
    )


def _states(db: Session) -> dict[str, str]:
    db.expire_all()
    return dict(
        db.execute(
            select(User.email, Notification.email_state).join(
                Notification, Notification.user_id == User.id
            )
        ).all()  # type: ignore[arg-type]
    )


def test_a_refused_address_does_not_hold_up_the_daily_summary(
    mail_app: FastAPI, mail_settings, db: Session, fake_smtp
) -> None:
    _two_daily_readers(mail_app, db)
    fake_smtp.fail_for = {"bikash@example.com"}  # first in line
    result = jobs.send_digests(db, mail_settings)
    db.commit()
    assert (result["sent"], result["refused"]) == (1, 1)
    assert [m["To"] for m in fake_smtp.sent] == ["asha@example.com"]
    assert _states(db) == {"bikash@example.com": "failed", "asha@example.com": "sent"}
    assert jobs.send_digests(db, mail_settings)["notifications"] == 0


def test_a_lost_connection_never_sends_a_summary_twice(
    mail_app: FastAPI, mail_settings, db: Session, fake_smtp, monkeypatch: pytest.MonkeyPatch
) -> None:
    from app.core.mail import MailConnectionError

    _two_daily_readers(mail_app, db)
    send = fake_smtp.send_message

    def drop_after_first(self: Any, message: Any) -> None:
        if fake_smtp.sent:
            raise smtplib.SMTPServerDisconnected("connection lost")
        send(self, message)

    monkeypatch.setattr(fake_smtp, "send_message", drop_after_first)
    with pytest.raises(MailConnectionError):
        jobs.send_digests(db, mail_settings)
    db.rollback()  # what the job runner does when a task fails
    assert _states(db) == {"bikash@example.com": "sent", "asha@example.com": "digest"}
    monkeypatch.setattr(fake_smtp, "send_message", send)
    assert jobs.send_digests(db, mail_settings)["sent"] == 1  # the retry
    db.commit()
    assert [m["To"] for m in fake_smtp.sent] == ["bikash@example.com", "asha@example.com"]


def test_due_soon_reminders_once_per_due_date(app: FastAPI, settings, db: Session) -> None:
    _asha, bikash, _project, asha_api, _ = _world(app, db)
    soon = (datetime.now(UTC).astimezone(settings.tz).date() + timedelta(days=1)).isoformat()
    issue = asha_api.post(
        "/projects/MKT/issues",
        json={"title": "Due", "assignee_id": str(bikash.id), "due_date": soon},
    ).json()
    asha_api.post(
        "/projects/MKT/issues",
        json={"title": "Later", "assignee_id": str(bikash.id), "due_date": "2099-01-01"},
    )
    assert jobs.due_soon(db, settings)["reminders"] == 1
    assert jobs.due_soon(db, settings)["reminders"] == 0
    db.commit()
    reminder = db.scalar(select(Notification).where(Notification.kind == "due_soon"))
    assert reminder is not None and reminder.payload["issue_key"] == issue["key"]
    assert reminder.payload["due_label"] == "tomorrow"


def test_admins_hear_about_status_problems_once_a_day(app: FastAPI, settings, db: Session) -> None:
    admin = make_user(db, "admin@example.com", is_admin=True)
    make_user(db, "someone@example.com")
    first = jobs.watch_status(db, settings)
    again = jobs.watch_status(db, settings)
    db.commit()
    assert first["alerts"] >= 1 and again["alerts"] == 0  # no backup yet, no worker heartbeat
    items = signed_in(app, admin).get("/notifications").json()["items"]
    assert items and items[0]["link"] == "/admin/status"
    assert db.scalar(text("SELECT count(DISTINCT user_id) FROM notifications")) == 1


def test_no_smtp_means_no_email_work(app: FastAPI, settings, db: Session) -> None:
    database = Database(settings)
    try:
        assert jobs.sweep_email(database, settings) == {"sent": 0, "skipped": "smtp not configured"}
    finally:
        database.dispose()


def _ticket_for(db: Session, project: Project, title: str) -> tuple[User, Issue]:
    """An issue raised as a ticket by a requester account (not a project member)."""
    requester = make_user(db, "req@example.com", "Rita", account_type="requester")
    todo = next(s for s in statuses(db, project).values() if s.category == "todo")
    issue = Issue(
        project_id=project.id,
        number=1,
        title=title,
        status_id=todo.id,
        reporter_id=requester.id,
        rank="a0",
    )
    db.add(issue)
    db.flush()
    db.add(Ticket(issue_id=issue.id, project_id=project.id, requester_id=requester.id))
    db.commit()
    return requester, issue


def _send(
    db: Session, settings: Any, kind: str, to: User, actor: User, issue: Issue, payload: dict
) -> None:
    notify(
        db,
        settings,
        kind=kind,
        recipients=[to.id],
        actor_id=actor.id,
        project_id=issue.project_id,
        issue_id=issue.id,
        payload=payload,
        ticket_issue_id=issue.id,
    )
    db.commit()


def test_requesters_see_their_ticket_notifications_and_link_to_the_portal(
    app: FastAPI, settings, db: Session
) -> None:
    asha, _bikash, project, _asha_api, _ = _world(app, db)
    requester, issue = _ticket_for(db, project, "Laptop broken")
    reply = {
        "issue_key": "MKT-1",
        "title": "Laptop broken",
        "author_name": "Asha",
        "excerpt": "On it",
    }
    _send(db, settings, "ticket_reply", requester, asha, issue, reply)
    status = {"issue_key": "MKT-1", "title": "Laptop broken", "status": "Done", "category": "done"}
    _send(db, settings, "ticket_status", requester, asha, issue, status)
    api = signed_in(app, requester)
    items = api.get("/notifications").json()["items"]
    assert len(items) == 2
    assert {n["link"] for n in items} == {"/portal/t/MKT-1"}
    texts = {n["text"] for n in items}
    assert "Asha replied to your request MKT-1: Laptop broken" in texts
    assert "Your request MKT-1 is now Done: Laptop broken" in texts
    assert api.get("/notifications/unread-count").json() == {"unread": 2}


def test_ticket_kinds_have_sentences_and_links() -> None:
    created = {
        "issue_key": "IT-4",
        "title": "VPN",
        "requester_name": "Rita",
        "request_type": "Access",
    }
    assert describe("ticket_created", created) == "Rita raised IT-4 (Access): VPN"
    assert link_for("ticket_created", created) == "/i/IT-4"
    breached = {"issue_key": "IT-4", "title": "VPN", "target": "first_response", "due_at": "x"}
    assert describe("sla_breached", breached) == "IT-4 missed its first response target: VPN"
    leveled = {**breached, "target": "resolution", "level": "L2"}
    assert describe("sla_breached", leveled) == "IT-4 (L2) missed its resolution target: VPN"
    assert link_for("ticket_status", breached) == "/portal/t/IT-4"
    assert link_for("assigned", breached, recipient_is_requester=True) == "/portal/t/IT-4"


def test_sweep_emails_requesters_about_their_own_tickets(
    mail_app: FastAPI, mail_settings, db: Session, fake_smtp
) -> None:
    asha, _bikash, project, _asha_api, _ = _world(mail_app, db)
    requester, issue = _ticket_for(db, project, "Laptop")
    reply = {"issue_key": "MKT-1", "title": "Laptop", "author_name": "Asha"}
    _send(db, mail_settings, "ticket_reply", requester, asha, issue, reply)
    database = Database(mail_settings)
    try:
        assert jobs.sweep_email(database, mail_settings)["sent"] == 1
    finally:
        database.dispose()
    message = fake_smtp.sent[0]
    assert "/portal/t/MKT-1" in message.get_content()
    assert message["Subject"] == "[Planwise] MKT-1: Laptop"
