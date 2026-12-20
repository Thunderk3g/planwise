"""Global admin: people, the status page (architecture.md 9.6) and the audit trail."""

from __future__ import annotations

import shutil
import uuid
from datetime import UTC, date, datetime, timedelta
from typing import Any

from sqlalchemy import delete, func, select, text
from sqlalchemy.orm import Session

from app import licence
from app.config import Settings
from app.core.errors import AppError
from app.core.ratelimit import RateLimiter
from app.core.session import Actor
from app.core.text import clean_line
from app.models import (
    Attachment,
    AuditEvent,
    Invite,
    JobRun,
    Notification,
    Project,
    ProjectMember,
    User,
)
from app.services import clients
from app.services.auth import invite_out, revoke_sessions
from app.services.common import audit, field_error, utcnow

DOCS = "docs/ops.md"


# --- people ---------------------------------------------------------------------------
def list_users(db: Session, limiter: RateLimiter) -> dict[str, Any]:
    project_counts = dict(
        db.execute(
            select(ProjectMember.user_id, func.count()).group_by(ProjectMember.user_id)
        ).all()
    )
    rows = db.scalars(
        select(User).order_by(User.is_active.desc(), func.lower(User.display_name))
    ).all()
    pending = db.scalars(
        select(Invite)
        .where(Invite.accepted_at.is_(None), Invite.revoked_at.is_(None))
        .order_by(Invite.created_at.desc())
        .limit(200)
    ).all()
    client_rows = clients.by_id(db, [u.client_id for u in rows] + [i.client_id for i in pending])
    locked = limiter.locked_emails([u.email for u in rows])
    users = [
        {
            "id": u.id,
            "email": u.email,
            "display_name": u.display_name,
            "is_admin": u.is_admin,
            "is_active": u.is_active,
            "account_type": u.account_type,
            "client": clients.brief(client_rows.get(u.client_id) if u.client_id else None),
            "ai_access": u.ai_access,
            "last_login_at": u.last_login_at,
            "created_at": u.created_at,
            "deactivated_at": u.deactivated_at,
            "projects": project_counts.get(u.id, 0),
            "sign_in_locked": u.email.strip().lower() in locked,
        }
        for u in rows
    ]
    projects = {p.id: p for p in db.scalars(select(Project))}
    invites = [
        invite_out(
            i,
            projects.get(i.project_id) if i.project_id else None,
            client_rows.get(i.client_id) if i.client_id else None,
        )
        for i in pending
    ]
    return {"users": users, "invites": invites}


def update_user(
    db: Session, actor: Actor, user_id: uuid.UUID, changes: dict[str, Any], ip: str | None
) -> dict[str, Any]:
    user = db.get(User, user_id)
    if user is None:
        raise AppError("not_found", message="We can't find that person.")
    to_requester = changes.get("account_type") == "requester"
    if user.id == actor.user_id and (
        changes.get("is_active") is False
        or changes.get("is_admin") is False
        or (to_requester and not user.is_requester)
    ):
        raise AppError(
            "conflict",
            message="You can't remove your own admin rights or deactivate yourself. "
            "Ask another admin.",
        )
    if "account_type" in changes and changes["account_type"] is None:
        raise field_error("account_type", "Choose a staff or requester account.")
    final_type = changes.get("account_type") or user.account_type
    # The licence caps active staff accounts: reactivating someone, or turning a requester
    # into staff, needs a free place.
    final_active = changes["is_active"] if changes.get("is_active") is not None else user.is_active
    takes_place = final_active and final_type == "staff"
    took_place = user.is_active and user.account_type == "staff"
    if takes_place and not took_place and licence.active_users(db) >= licence.MAX_USERS:
        raise AppError("user_limit")
    if final_type == "requester" and changes.get("is_admin") is True:
        raise field_error(
            "is_admin", "A requester account can't be an admin. Make it a staff account first."
        )
    if "display_name" in changes:
        name = clean_line(changes["display_name"] or "")
        if not name:
            raise field_error("display_name", "Enter a name.")
        user.display_name = name[:80]
    if final_type != user.account_type:
        _change_account_type(db, actor, user, final_type, ip)
    if (
        "is_admin" in changes
        and changes["is_admin"] is not None
        and changes["is_admin"] != user.is_admin
    ):
        user.is_admin = bool(changes["is_admin"])
        audit(
            db,
            actor.user_id,
            "user.admin_granted" if user.is_admin else "user.admin_removed",
            target_type="user",
            target_id=user.id,
            ip=ip,
        )
    if "ai_access" in changes and bool(changes["ai_access"]) != user.ai_access:
        if changes["ai_access"] and final_type == "requester":
            raise field_error(
                "ai_access",
                "A requester account only uses the help portal. Make it a staff account first.",
            )
        user.ai_access = bool(changes["ai_access"])
        audit(
            db,
            actor.user_id,
            "user.ai_access_granted" if user.ai_access else "user.ai_access_removed",
            target_type="user",
            target_id=user.id,
            ip=ip,
        )
    if (
        "is_active" in changes
        and changes["is_active"] is not None
        and changes["is_active"] != user.is_active
    ):
        user.is_active = bool(changes["is_active"])
        user.deactivated_at = None if user.is_active else utcnow()
        if not user.is_active:
            revoke_sessions(db, user.id, "deactivated")
        audit(
            db,
            actor.user_id,
            "user.reactivated" if user.is_active else "user.deactivated",
            target_type="user",
            target_id=user.id,
            ip=ip,
        )
    if "client_id" in changes:
        client_id = clients.check(db, changes["client_id"])
        if client_id != user.client_id:
            audit(
                db,
                actor.user_id,
                "user.client_changed",
                target_type="user",
                target_id=user.id,
                ip=ip,
                details={
                    "from": str(user.client_id) if user.client_id else None,
                    "to": str(client_id) if client_id else None,
                },
            )
            user.client_id = client_id
    db.flush()
    return {
        "id": user.id,
        "email": user.email,
        "display_name": user.display_name,
        "is_admin": user.is_admin,
        "is_active": user.is_active,
        "account_type": user.account_type,
        "client": clients.brief_of(db, user.client_id),
        "ai_access": user.ai_access,
    }


def _change_account_type(
    db: Session, actor: Actor, user: User, account_type: str, ip: str | None
) -> None:
    """A requester only uses the help portal: no project memberships, no admin rights."""
    previous = user.account_type
    user.account_type = account_type
    removed = 0
    if account_type == "requester":
        removed = db.execute(delete(ProjectMember).where(ProjectMember.user_id == user.id)).rowcount
        if user.is_admin:
            user.is_admin = False
            audit(
                db,
                actor.user_id,
                "user.admin_removed",
                target_type="user",
                target_id=user.id,
                ip=ip,
            )
        if user.ai_access:
            user.ai_access = False
            audit(
                db,
                actor.user_id,
                "user.ai_access_removed",
                target_type="user",
                target_id=user.id,
                ip=ip,
            )
    audit(
        db,
        actor.user_id,
        "user.account_type_changed",
        target_type="user",
        target_id=user.id,
        ip=ip,
        details={"from": previous, "to": account_type, "memberships_removed": removed or 0},
    )


def audit_log(db: Session, limit: int = 200) -> list[dict[str, Any]]:
    names = dict(db.execute(select(User.id, User.display_name)).all())
    return [
        {
            "id": e.id,
            "created_at": e.created_at,
            "actor": names.get(e.actor_id) if e.actor_id else "Planwise",
            "action": e.action,
            "target_type": e.target_type,
            "target_id": e.target_id,
            "details": e.details,
        }
        for e in db.scalars(select(AuditEvent).order_by(AuditEvent.created_at.desc()).limit(limit))
    ]


# --- status page ----------------------------------------------------------------------
def _check(key: str, title: str, level: str, summary: str, fix: str, **data: Any) -> dict[str, Any]:
    return {
        "key": key,
        "title": title,
        "level": level,
        "summary": summary,
        "fix": fix,
        "data": data,
    }


def _latest(db: Session, job: str) -> JobRun | None:
    return db.scalar(
        select(JobRun).where(JobRun.job == job).order_by(JobRun.started_at.desc()).limit(1)
    )


def _ago(moment: datetime, now: datetime) -> str:
    seconds = int((now - moment).total_seconds())
    if seconds < 120:
        return f"{seconds} seconds ago"
    if seconds < 7200:
        return f"{seconds // 60} minutes ago"
    if seconds < 172800:
        return f"{seconds // 3600} hours ago"
    return f"{seconds // 86400} days ago"


def backup_check(db: Session, now: datetime) -> dict[str, Any]:
    title = "Backups"
    last = _latest(db, "backup")
    good = db.scalar(
        select(JobRun)
        .where(JobRun.job == "backup", JobRun.status == "ok")
        .order_by(JobRun.finished_at.desc())
        .limit(1)
    )
    fix = f"See 'Backups' in {DOCS}: check `docker compose logs backup`."
    if good is None or good.finished_at is None:
        level = "critical" if last and last.status == "failed" else "warn"
        return _check("backups", title, level, "No verified backup yet.", fix)
    age = now - good.finished_at
    detail = good.detail or {}
    level, summary = "ok", f"Last verified backup {_ago(good.finished_at, now)}."
    if last and last.status == "failed" and last.started_at > good.finished_at:
        level, summary = "critical", f"The last backup failed: {(last.error or '')[:200]}"
    elif age > timedelta(hours=50):
        level = "critical"
    elif age > timedelta(hours=26):
        level = "warn"
    if detail.get("offsite") == "not_configured" and level == "ok":
        level, summary = "warn", summary + " Off-site copies (GitHub) are not set up."
    expiry = detail.get("token_expires") or ""
    days_left = None
    if expiry:
        try:
            expires = datetime.fromisoformat(
                expiry.replace(" UTC", "+00:00").replace("Z", "+00:00")
            )
            days_left = (expires - now).days
        except ValueError:
            days_left = None
    if days_left is not None and days_left < 14 and level == "ok":
        level = "warn"
        summary += f" The GitHub backup token expires in {days_left} days."
    return _check(
        "backups",
        title,
        level,
        summary,
        fix,
        last_ok=good.finished_at,
        offsite=detail.get("offsite"),
        token_days_left=days_left,
        tls=detail.get("tls"),
    )


def worker_check(db: Session, now: datetime) -> dict[str, Any]:
    beat = db.scalar(
        select(JobRun.finished_at).where(JobRun.job == "worker", JobRun.period_key == "heartbeat")
    )
    fix = f"See 'Worker' in {DOCS}: run `docker compose restart worker`."
    if beat is None:
        return _check("worker", "Background worker", "warn", "The worker has not run yet.", fix)
    age = now - beat
    level = (
        "ok"
        if age < timedelta(minutes=5)
        else "warn"
        if age < timedelta(minutes=15)
        else "critical"
    )
    return _check(
        "worker", "Background worker", level, f"Last ran {_ago(beat, now)}.", fix, last_tick=beat
    )


def disk_check(db: Session, settings: Settings) -> dict[str, Any]:
    fix = f"See 'Disk space' in {DOCS}."
    try:
        usage = shutil.disk_usage(settings.attachments_dir)
    except OSError:
        return _check("disk", "Disk space", "warn", "Couldn't read disk usage.", fix)
    used_ratio = usage.used / usage.total if usage.total else 0
    level = "ok" if used_ratio < 0.8 else "warn" if used_ratio < 0.9 else "critical"
    attachments = db.scalar(
        select(func.coalesce(func.sum(Attachment.size_bytes), 0)).where(
            Attachment.state != "deleted"
        )
    )
    database = db.scalar(text("SELECT pg_database_size(current_database())"))
    gib = 1024**3
    summary = f"{used_ratio:.0%} used, {usage.free / gib:.1f} GB free."
    return _check(
        "disk",
        "Disk space",
        level,
        summary,
        fix,
        total=usage.total,
        free=usage.free,
        attachments_bytes=int(attachments or 0),
        database_bytes=int(database or 0),
    )


def email_check(db: Session, settings: Settings) -> dict[str, Any]:
    fix = f"See 'Email' in {DOCS}."
    if not settings.smtp_configured:
        return _check(
            "email",
            "Email",
            "ok",
            "Email is not set up (optional). People see notifications in Planwise only.",
            fix,
            configured=False,
        )
    pending = db.scalar(
        select(func.count()).select_from(Notification).where(Notification.email_state == "pending")
    )
    last_sent = db.scalar(select(func.max(Notification.sent_at)))
    run = _latest(db, "email_health")
    level, summary = "ok", f"Email is set up. {pending} waiting to send."
    error = None
    if run is not None and run.status == "failed":
        level, error = "critical", run.error
        summary = f"Email isn't sending: {(run.error or '')[:200]}"
    elif pending and pending > 100:
        level = "warn"
    return _check(
        "email",
        "Email",
        level,
        summary,
        fix,
        configured=True,
        pending=pending,
        last_sent=last_sent,
        last_error=error,
    )


def tls_check(db: Session, now: datetime) -> dict[str, Any]:
    fix = f"See 'HTTPS certificate' in {DOCS}."
    good = db.scalar(
        select(JobRun)
        .where(JobRun.job == "backup", JobRun.status == "ok")
        .order_by(JobRun.finished_at.desc())
        .limit(1)
    )
    tls = (good.detail or {}).get("tls") if good else None
    if not tls or not tls.get("not_after"):
        return _check(
            "tls",
            "HTTPS certificate",
            "ok",
            "Certificate details appear after the first backup.",
            fix,
        )
    try:
        not_after = datetime.strptime(tls["not_after"], "%b %d %H:%M:%S %Y %Z").replace(tzinfo=UTC)
    except ValueError:
        return _check(
            "tls", "HTTPS certificate", "warn", "Couldn't read the certificate date.", fix
        )
    days = (not_after - now).days
    level = "ok" if days > 14 else "warn" if days > 3 else "critical"
    return _check(
        "tls",
        "HTTPS certificate",
        level,
        f"Valid for {days} more days.",
        fix,
        not_after=not_after,
        root_fingerprint=tls.get("root_fingerprint"),
    )


def _day(d: date) -> str:
    return f"{d.day} {d:%b %Y}"


def licence_check(db: Session, settings: Settings) -> dict[str, Any]:
    """The licence fixed in app.licence: its end date and the places used."""
    info = licence.state(db, settings.tz)
    places = f"{info['users']} of {info['max_users']} people have an account" + (
        f" and {info['open_invites']} invites are open." if info["open_invites"] else "."
    )
    renew = f"See 'Licence' in {DOCS}: ask Wisp-tech for a release with new dates."
    if info["expired"]:
        return _check(
            "licence",
            "Licence",
            "critical",
            f"The licence ended on {_day(licence.LICENCE_END)}. Planwise is read-only: people "
            f"can view and export, but not change anything. {places}",
            renew,
            **info,
        )
    if info["ending_soon"]:
        days = info["days_left"]
        return _check(
            "licence",
            "Licence",
            "warn",
            f"The licence ends on {_day(licence.LICENCE_END)}, in {days} "
            f"day{'s' if days != 1 else ''}. After that Planwise is read-only. {places}",
            renew,
            **info,
        )
    if not info["places_left"]:
        return _check(
            "licence",
            "Licence",
            "warn",
            f"All {info['max_users']} places are used: {places}",
            f"See 'Licence' in {DOCS}: deactivate people who have left, or cancel open invites.",
            **info,
        )
    return _check(
        "licence",
        "Licence",
        "ok",
        f"Licensed until {_day(licence.LICENCE_END)}. {places}",
        f"See 'Licence' in {DOCS}.",
        **info,
    )


def status_checks(db: Session, settings: Settings) -> list[dict[str, Any]]:
    now = utcnow()
    return [
        licence_check(db, settings),
        backup_check(db, now),
        worker_check(db, now),
        disk_check(db, settings),
        email_check(db, settings),
        tls_check(db, now),
    ]


def needs_attention(db: Session, settings: Settings) -> bool:
    return any(c["level"] != "ok" for c in status_checks(db, settings))


def today_local(settings: Settings) -> date:
    return utcnow().astimezone(settings.tz).date()
