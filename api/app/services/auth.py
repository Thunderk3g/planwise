"""Sign-in, sessions, invites and password resets (architecture.md 4.2, 4.3)."""

from __future__ import annotations

import logging
import uuid
from dataclasses import dataclass
from datetime import UTC, datetime, timedelta
from typing import Any

from sqlalchemy import func, select, update
from sqlalchemy.orm import Session

from app import licence
from app.config import Settings
from app.core.errors import AppError
from app.core.ratelimit import RateLimiter
from app.core.security import (
    check_password_rules,
    csrf_token,
    hash_password,
    hash_token,
    needs_rehash,
    new_token,
    verify_password,
)
from app.core.session import ABSOLUTE_TIMEOUT, IDLE_TIMEOUT, Actor, iso
from app.core.text import clean_line
from app.models import (
    Client,
    Invite,
    NotificationPref,
    PasswordReset,
    Project,
    ProjectMember,
    User,
    UserSession,
)
from app.services import clients, integrations
from app.services.common import audit, check_email, field_error, find_user_by_email, utcnow

logger = logging.getLogger("planwise.auth")

INVITE_TTL = timedelta(hours=72)
ACCOUNT_TYPES = ("staff", "requester")


@dataclass(frozen=True)
class SignIn:
    token: str
    user: User
    session: UserSession


RESET_TTL = timedelta(hours=24)


# --- sessions -----------------------------------------------------------------------
def create_session(db: Session, user: User, ip: str | None, user_agent: str | None) -> SignIn:
    token = new_token()
    now = utcnow()
    user_session = UserSession(
        user_id=user.id,
        token_hash=hash_token(token),
        last_activity_at=now,
        expires_at=now + ABSOLUTE_TIMEOUT,
        ip=ip,
        user_agent=(user_agent or "")[:300] or None,
    )
    db.add(user_session)
    user.last_login_at = now
    db.flush()
    return SignIn(token, user, user_session)


def actor_for(sign_in: SignIn) -> Actor:
    s, u = sign_in.session, sign_in.user
    return Actor(
        user_id=u.id,
        session_id=s.id,
        email=u.email,
        display_name=u.display_name,
        is_admin=u.is_admin,
        idle_deadline=min(s.last_activity_at + IDLE_TIMEOUT, s.expires_at),
        absolute_deadline=s.expires_at,
        account_type=u.account_type,
        ai_access=u.ai_access,
    )


def revoke_sessions(
    db: Session, user_id: uuid.UUID, reason: str, *, keep: uuid.UUID | None = None
) -> None:
    query = update(UserSession).where(
        UserSession.user_id == user_id, UserSession.revoked_at.is_(None)
    )
    if keep is not None:
        query = query.where(UserSession.id != keep)
    db.execute(query.values(revoked_at=utcnow(), revoke_reason=reason))


def login(
    db: Session,
    limiter: RateLimiter,
    settings: Settings,
    email: str,
    password: str,
    ip: str | None,
    user_agent: str | None,
) -> SignIn:
    try:
        limiter.check_login_allowed(email, ip)
    except AppError as exc:
        if exc.code == "account_locked":
            raise _locked_error(settings, exc.details.get("retry_at_epoch")) from exc
        raise
    user = find_user_by_email(db, email)
    # Password checks are slow on purpose and only two run at a time. Give the database
    # connection back first, so a queue of sign-ins cannot use up the connection pool.
    db.commit()
    ok = verify_password(user.password_hash if user else None, password)
    if not ok or user is None or not user.is_active:
        locked = limiter.record_login_failure(email, ip)
        logger.info(
            "sign-in failed",
            extra={
                "reason": "unknown_account" if user is None else "wrong_password_or_inactive",
                "locked": locked,
                "user_id": str(user.id) if user else None,
            },
        )
        if locked:
            retry = int(utcnow().timestamp()) + 15 * 60
            raise _locked_error(settings, retry)
        raise AppError("invalid_credentials")
    limiter.record_login_success(email, ip)
    if needs_rehash(user.password_hash):
        user.password_hash = hash_password(password)
    sign_in = create_session(db, user, ip, user_agent)
    logger.info("signed in", extra={"user_id": str(user.id)})
    return sign_in


def _locked_error(settings: Settings, retry_at_epoch: int | None) -> AppError:
    when = ""
    if retry_at_epoch:
        local = datetime.fromtimestamp(retry_at_epoch, tz=UTC).astimezone(settings.tz)
        when = f" after {local:%H:%M}"
    return AppError(
        "account_locked",
        message=(
            f"Too many failed sign-ins for this account. Try again{when}, "
            "or ask a Planwise admin to clear the lock."
        ),
        details={"retry_at_epoch": retry_at_epoch},
    )


def logout(db: Session, actor: Actor) -> None:
    db.execute(
        update(UserSession)
        .where(UserSession.id == actor.session_id)
        .values(revoked_at=utcnow(), revoke_reason="logout")
    )
    logger.info("signed out", extra={"user_id": str(actor.user_id)})


def me(db: Session, settings: Settings, actor: Actor) -> dict[str, Any]:
    user = db.get(User, actor.user_id)
    assert user is not None
    return {
        "user": {
            "id": user.id,
            "email": user.email,
            "display_name": user.display_name,
            "is_admin": user.is_admin,
            "account_type": user.account_type,
            "client": clients.brief_of(db, user.client_id),
        },
        "csrf_token": csrf_token(settings.planwise_secret_key.get_secret_value(), actor.session_id),
        "build": settings.planwise_version,
        "time_zone": settings.planwise_tz,
        "smtp_configured": settings.smtp_configured,
        "ai": integrations.public_state(db, settings, actor),
        "session": session_deadlines(actor),
        "licence": licence.state(db, settings.tz),
    }


def session_deadlines(actor: Actor) -> dict[str, str]:
    return {
        "idle_deadline": iso(actor.idle_deadline),
        "absolute_deadline": iso(actor.absolute_deadline),
    }


PASSWORD_TRIES = 10  # per person in PASSWORD_TRIES_WINDOW; a person changing it needs one or two
PASSWORD_TRIES_WINDOW = 15 * 60


def change_password(
    db: Session, limiter: RateLimiter, actor: Actor, current: str, new: str
) -> None:
    user = db.get(User, actor.user_id)
    assert user is not None
    # Whoever holds a signed-in browser must not be able to guess the password through this
    # form: sign-in locks after five wrong tries, this was only held back by the write limit.
    wait = limiter.hit(f"password:{user.id}", PASSWORD_TRIES, PASSWORD_TRIES_WINDOW)
    if wait:
        raise AppError("rate_limited", headers={"Retry-After": str(wait)})
    db.commit()  # no connection is held while passwords are hashed (see login)
    if not verify_password(user.password_hash, current):
        raise field_error("current_password", "Your current password isn't right.")
    check_password_rules(new, email=user.email)
    user.password_hash = hash_password(new)
    user.password_changed_at = utcnow()
    revoke_sessions(db, user.id, "password_changed", keep=actor.session_id)
    audit(db, user.id, "password.changed", target_type="user", target_id=user.id)


# --- invites ------------------------------------------------------------------------
def invite_out(
    invite: Invite, project: Project | None = None, client: Client | None = None
) -> dict[str, Any]:
    now = utcnow()
    if invite.accepted_at:
        state = "accepted"
    elif invite.revoked_at:
        state = "revoked"
    elif invite.expires_at <= now:
        state = "expired"
    else:
        state = "pending"
    return {
        "id": invite.id,
        "email": invite.email,
        "make_admin": invite.make_admin,
        "account_type": invite.account_type,
        "project": {"id": project.id, "key": project.key, "name": project.name}
        if project
        else None,
        "project_role": invite.project_role,
        "client": clients.brief(client),
        "expires_at": invite.expires_at,
        "created_at": invite.created_at,
        "state": state,
    }


def create_invite(
    db: Session,
    settings: Settings,
    actor_id: uuid.UUID | None,
    email: str,
    *,
    make_admin: bool = False,
    project_key: str | None = None,
    project_role: str | None = None,
    ip: str | None = None,
    account_type: str = "staff",
    client_id: uuid.UUID | None = None,
) -> tuple[Invite, str, Project | None]:
    email = check_email(email)
    if account_type not in ACCOUNT_TYPES:
        raise field_error("account_type", "Choose a staff or requester account.")
    if account_type == "requester" and (make_admin or project_key):
        raise field_error(
            "account_type",
            "A requester account only uses the help portal, so it can't join projects "
            "or be an admin.",
        )
    if find_user_by_email(db, email):
        raise AppError(
            "conflict",
            message="Someone with this email already has an account. Add them to projects instead.",
        )
    client_id = clients.check(db, client_id)
    # The licence caps active staff accounts; open staff invites hold a place until used or
    # cancelled. Help desk requesters (portal-only accounts) don't count.
    if (
        account_type == "staff"
        and licence.active_users(db) + licence.open_invites(db) >= licence.MAX_USERS
    ):
        raise AppError("user_limit")
    project = None
    if project_key:
        project = db.scalar(select(Project).where(Project.key == project_key.upper()))
        if project is None:
            raise field_error("project_key", "There is no project with that key.")
        project_role = project_role or "member"
    else:
        project_role = None
    now = utcnow()
    db.execute(
        update(Invite)
        .where(
            func.lower(Invite.email) == email.lower(),
            Invite.accepted_at.is_(None),
            Invite.revoked_at.is_(None),
        )
        .values(revoked_at=now)
    )
    token = new_token()
    invite = Invite(
        email=email,
        token_hash=hash_token(token),
        invited_by=actor_id,
        make_admin=make_admin,
        project_id=project.id if project else None,
        project_role=project_role,
        expires_at=now + INVITE_TTL,
        account_type=account_type,
        client_id=client_id,
    )
    db.add(invite)
    db.flush()
    audit(
        db,
        actor_id,
        "invite.created",
        target_type="invite",
        target_id=invite.id,
        ip=ip,
        details={
            "email": email,
            "make_admin": make_admin,
            "project": project_key,
            "account_type": account_type,
            "client_id": str(client_id) if client_id else None,
        },
    )
    return invite, f"{settings.public_url}/accept#token={token}", project


def _valid_invite(db: Session, token: str, *, lock: bool = False) -> Invite:
    query = select(Invite).where(Invite.token_hash == hash_token(token))
    if lock:
        # populate_existing: a copy read earlier in this request must not hide a change.
        query = query.with_for_update().execution_options(populate_existing=True)
    invite = db.scalar(query)
    if (
        invite is None
        or invite.accepted_at is not None
        or invite.revoked_at is not None
        or invite.expires_at <= utcnow()
    ):
        raise AppError("invite_invalid")
    return invite


def inspect_invite(db: Session, token: str) -> dict[str, Any]:
    invite = _valid_invite(db, token)
    inviter = db.get(User, invite.invited_by) if invite.invited_by else None
    return {
        "email": invite.email,
        "expires_at": invite.expires_at,
        "invited_by": inviter.display_name if inviter else None,
    }


def accept_invite(
    db: Session,
    token: str,
    display_name: str,
    password: str,
    ip: str | None,
    user_agent: str | None,
) -> SignIn:
    invite = _valid_invite(db, token)
    name = clean_line(display_name)
    if not name:
        raise field_error("display_name", "Enter your name as colleagues know you.")
    check_password_rules(password, email=invite.email)
    # Hash with no connection held (see login), then take the invite again, locked: it may
    # have been used or revoked in the meantime.
    db.commit()
    password_hash = hash_password(password)
    invite = _valid_invite(db, token, lock=True)
    if find_user_by_email(db, invite.email):
        raise AppError("invite_invalid")
    requester = invite.account_type == "requester"
    if not requester and licence.active_users(db) >= licence.MAX_USERS:
        raise AppError("user_limit")
    user = User(
        email=invite.email,
        display_name=name[:80],
        password_hash=password_hash,
        is_admin=invite.make_admin and not requester,
        account_type=invite.account_type,
        client_id=invite.client_id,
        password_changed_at=utcnow(),
    )
    db.add(user)
    db.flush()
    db.add(NotificationPref(user_id=user.id))
    if not requester and invite.project_id and invite.project_role:
        db.add(
            ProjectMember(project_id=invite.project_id, user_id=user.id, role=invite.project_role)
        )
    invite.accepted_at = utcnow()
    invite.accepted_user_id = user.id
    audit(db, user.id, "invite.accepted", target_type="invite", target_id=invite.id, ip=ip)
    return create_session(db, user, ip, user_agent)


def revoke_invite(db: Session, actor_id: uuid.UUID, invite_id: uuid.UUID, ip: str | None) -> None:
    invite = db.get(Invite, invite_id)
    if invite is None:
        raise AppError("not_found")
    if invite.accepted_at is None and invite.revoked_at is None:
        invite.revoked_at = utcnow()
        audit(db, actor_id, "invite.revoked", target_type="invite", target_id=invite.id, ip=ip)


# --- password resets ------------------------------------------------------------------
def create_reset(db: Session, settings: Settings, user: User, created_by: uuid.UUID | None) -> str:
    token = new_token()
    reset = PasswordReset(
        user_id=user.id,
        token_hash=hash_token(token),
        created_by=created_by,
        expires_at=utcnow() + RESET_TTL,
    )
    db.add(reset)
    db.flush()
    return f"{settings.public_url}/reset#token={token}"


def request_reset(
    db: Session, settings: Settings, limiter: RateLimiter, email: str
) -> tuple[User, str] | None:
    """Self-service reset: the user and link to email, or None. Callers answer the same."""
    if not settings.smtp_configured:
        return None
    if limiter.hit(f"reset:{email.strip().lower()}", 3, 3600):
        return None
    user = find_user_by_email(db, email)
    if user is None or not user.is_active:
        return None
    return user, create_reset(db, settings, user, None)


def _open_reset(db: Session, token: str, *, lock: bool) -> tuple[PasswordReset, User]:
    query = select(PasswordReset).where(PasswordReset.token_hash == hash_token(token))
    if lock:
        query = query.with_for_update().execution_options(populate_existing=True)
    reset = db.scalar(query)
    if reset is None or reset.used_at is not None or reset.expires_at <= utcnow():
        raise AppError("reset_invalid")
    user = db.get(User, reset.user_id, populate_existing=True)
    if user is None or not user.is_active:
        raise AppError("reset_invalid")
    return reset, user


def complete_reset(
    db: Session, token: str, password: str, ip: str | None, user_agent: str | None
) -> SignIn:
    _, user = _open_reset(db, token, lock=False)
    check_password_rules(password, email=user.email)
    # Hash with no connection held (see login), then take the reset again, locked: it may
    # have been used in the meantime.
    db.commit()
    password_hash = hash_password(password)
    reset, user = _open_reset(db, token, lock=True)
    now = utcnow()
    user.password_hash = password_hash
    user.password_changed_at = now
    db.execute(
        update(PasswordReset)
        .where(PasswordReset.user_id == user.id, PasswordReset.used_at.is_(None))
        .values(used_at=now)
    )
    revoke_sessions(db, user.id, "password_reset")
    audit(
        db,
        user.id,
        "password_reset.used",
        target_type="user",
        target_id=user.id,
        ip=ip,
        details={"created_by_admin": str(reset.created_by) if reset.created_by else None},
    )
    return create_session(db, user, ip, user_agent)
