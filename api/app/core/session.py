"""Sign-in sessions, CSRF and Origin checks, as pure ASGI middleware (architecture.md 4.2).

Runs before FastAPI reads the request body (B3). For every /api/v1 route that is not
public it loads the session, enforces the 30-minute idle and 8-hour absolute limits,
checks CSRF on unsafe methods, applies the per-person write limit, and puts the signed-in
`Actor` in `request.state.actor`.

Only unsafe methods count as activity (including POST /auth/activity, which the browser
sends while someone is typing or scrolling). GET requests never extend a session.
"""

from __future__ import annotations

import json
import logging
import re
import uuid
from dataclasses import dataclass
from datetime import UTC, datetime, timedelta
from functools import partial
from http.cookies import SimpleCookie
from urllib.parse import urlsplit

import anyio
from sqlalchemy import select, update
from sqlalchemy.dialects.postgresql import insert

from app.config import Settings
from app.core.errors import CATALOGUE, error_body
from app.core.middleware import ASGIApp, Message, Receive, Scope, Send, _header
from app.core.ratelimit import RateLimiter
from app.core.security import csrf_matches, hash_token
from app.db import Database
from app.models import User, UserActivityDay, UserSession

logger = logging.getLogger("planwise.auth")

COOKIE_NAME = "__Host-planwise_session"
# CADDY_TLS=off (plain HTTP): browsers refuse __Host- and Secure cookies without HTTPS.
HTTP_COOKIE_NAME = "planwise_session"
IDLE_TIMEOUT = timedelta(minutes=30)
ABSOLUTE_TIMEOUT = timedelta(hours=8)
SAFE_METHODS = frozenset({"GET", "HEAD", "OPTIONS"})
API_PREFIX = "/api/v1/"

# Routes that work without a session (architecture.md 4.1). The route-walk test checks
# that these are exactly the routes declared without a policy action.
PUBLIC_PATHS = frozenset(
    {
        "/api/v1/health",
        "/api/v1/auth/login",
        "/api/v1/auth/invites/inspect",
        "/api/v1/auth/invites/accept",
        "/api/v1/auth/password-reset/request",
        "/api/v1/auth/password-reset/complete",
    }
)
DOCS_PATHS = frozenset({"/api/v1/docs", "/api/v1/docs/oauth2-redirect", "/api/v1/openapi.json"})
# POST .../meetings/{id}/parts/{seq}: counted by its own limit (see ratelimit.py).
RECORDING_PART_PATH = re.compile(r"/api/v1/projects/[^/]+/meetings/[^/]+/parts/[^/]+")


@dataclass(frozen=True)
class Actor:
    user_id: uuid.UUID
    session_id: uuid.UUID
    email: str
    display_name: str
    is_admin: bool
    idle_deadline: datetime
    absolute_deadline: datetime
    account_type: str = "staff"
    ai_access: bool = False  # named by an admin to use Meetings and AI

    @property
    def is_requester(self) -> bool:
        """A portal-only account: raises tickets, never sees the internal app."""
        return self.account_type == "requester"


def iso(value: datetime) -> str:
    return value.astimezone(UTC).isoformat().replace("+00:00", "Z")


def _cookie(value: str, max_age: int, plain_http: bool) -> str:
    if plain_http:
        return f"{HTTP_COOKIE_NAME}={value}; Path=/; Max-Age={max_age}; HttpOnly; SameSite=Lax"
    return f"{COOKIE_NAME}={value}; Path=/; Max-Age={max_age}; HttpOnly; Secure; SameSite=Lax"


def session_cookie(token: str, *, max_age: int, plain_http: bool = False) -> str:
    return _cookie(token, max_age, plain_http)


def clear_session_cookie(*, plain_http: bool = False) -> str:
    return _cookie("", 0, plain_http)


def read_cookie(scope: Scope, *, plain_http: bool = False) -> str | None:
    raw = _header(scope, b"cookie")
    if not raw:
        return None
    jar: SimpleCookie = SimpleCookie()
    try:
        jar.load(raw.decode("latin-1"))
    except Exception:
        return None
    morsel = jar.get(HTTP_COOKIE_NAME if plain_http else COOKIE_NAME)
    return morsel.value if morsel and morsel.value else None


class SessionMiddleware:
    def __init__(
        self, app: ASGIApp, *, settings: Settings, db: Database, limiter: RateLimiter
    ) -> None:
        self.app = app
        self.settings = settings
        self.db = db
        self.limiter = limiter
        self.secret = settings.planwise_secret_key.get_secret_value()
        self.allow_docs = settings.planwise_env == "development"
        self.plain_http = settings.plain_http
        self.allow_http_origin = settings.plain_http or settings.planwise_env in (
            "development",
            "test",
        )

    async def __call__(self, scope: Scope, receive: Receive, send: Send) -> None:
        if scope["type"] != "http" or not scope.get("path", "").startswith(API_PREFIX):
            await self.app(scope, receive, send)
            return
        path = scope["path"]
        unsafe = scope.get("method", "GET") not in SAFE_METHODS
        state = scope.setdefault("state", {})
        state["actor"] = None

        if unsafe and not self.origin_ok(scope):
            logger.info("origin rejected", extra={"path": path})
            await send_error(send, "csrf_invalid")
            return
        if path in PUBLIC_PATHS or (self.allow_docs and path in DOCS_PATHS):
            await self.app(scope, receive, send)
            return

        token = read_cookie(scope, plain_http=self.plain_http)
        if not token:
            await send_error(send, "unauthenticated")
            return
        csrf = _header(scope, b"x-csrf-token")
        result = await anyio.to_thread.run_sync(
            partial(self.authenticate, token, unsafe, csrf.decode("latin-1") if csrf else None)
        )
        if isinstance(result, str):
            clear = result in ("session_expired_idle", "session_expired_absolute")
            await send_error(send, result, clear_cookie=clear, plain_http=self.plain_http)
            return
        actor = result
        if unsafe:
            is_part = scope.get("method") == "POST" and RECORDING_PART_PATH.fullmatch(path)
            check = self.limiter.check_recording_part if is_part else self.limiter.check_write
            wait = await anyio.to_thread.run_sync(check, str(actor.user_id))
            if wait:
                await send_error(send, "rate_limited", retry_after=wait)
                return
        state["actor"] = actor

        deadlines = [
            (b"x-session-idle-deadline", iso(actor.idle_deadline).encode()),
            (b"x-session-absolute-deadline", iso(actor.absolute_deadline).encode()),
        ]

        async def send_with_deadlines(message: Message) -> None:
            if message["type"] == "http.response.start":
                message["headers"] = [*message.get("headers", []), *deadlines]
            await send(message)

        await self.app(scope, receive, send_with_deadlines)

    def origin_ok(self, scope: Scope) -> bool:
        origin = _header(scope, b"origin")
        if origin is None:
            return True  # not a browser; authenticated writes still need the CSRF token
        host = (_header(scope, b"host") or b"").decode("latin-1").lower()
        parts = urlsplit(origin.decode("latin-1"))
        schemes = ("https", "http") if self.allow_http_origin else ("https",)
        return parts.scheme in schemes and parts.netloc.lower() == host and bool(host)

    def authenticate(self, token: str, unsafe: bool, csrf: str | None) -> Actor | str:
        now = datetime.now(UTC)
        with self.db.session() as session, session.begin():
            row = session.execute(
                select(UserSession, User)
                .join(User, User.id == UserSession.user_id)
                .where(UserSession.token_hash == hash_token(token))
            ).first()
            if row is None:
                return "unauthenticated"
            user_session, user = row
            if user_session.revoked_at is not None or not user.is_active:
                return "unauthenticated"
            reason = None
            if now >= user_session.expires_at:
                reason = "session_expired_absolute"
            elif now >= user_session.last_activity_at + IDLE_TIMEOUT:
                reason = "session_expired_idle"
            if reason:
                session.execute(
                    update(UserSession)
                    .where(UserSession.id == user_session.id)
                    .values(revoked_at=now, revoke_reason=reason.removeprefix("session_expired_"))
                )
                logger.info("session ended", extra={"user_id": str(user.id), "reason": reason})
                return reason
            last_activity = user_session.last_activity_at
            if unsafe:
                if not csrf_matches(self.secret, user_session.id, csrf):
                    logger.info("csrf rejected", extra={"user_id": str(user.id)})
                    return "csrf_invalid"
                last_activity = now
                session.execute(
                    update(UserSession)
                    .where(UserSession.id == user_session.id)
                    .values(last_activity_at=now)
                )
                session.execute(
                    insert(UserActivityDay)
                    .values(user_id=user.id, day=now.astimezone(self.settings.tz).date())
                    .on_conflict_do_nothing()
                )
            return Actor(
                user_id=user.id,
                session_id=user_session.id,
                email=user.email,
                display_name=user.display_name,
                is_admin=user.is_admin,
                idle_deadline=min(last_activity + IDLE_TIMEOUT, user_session.expires_at),
                absolute_deadline=user_session.expires_at,
                account_type=user.account_type,
                ai_access=user.ai_access,
            )


async def send_error(
    send: Send,
    code: str,
    *,
    clear_cookie: bool = False,
    retry_after: int | None = None,
    plain_http: bool = False,
) -> None:
    spec = CATALOGUE[code]
    body = json.dumps(error_body(code, spec.message)).encode()
    headers = [
        (b"content-type", b"application/json"),
        (b"content-length", str(len(body)).encode()),
    ]
    if clear_cookie:
        headers.append((b"set-cookie", clear_session_cookie(plain_http=plain_http).encode()))
    if retry_after:
        headers.append((b"retry-after", str(retry_after).encode()))
    await send({"type": "http.response.start", "status": spec.status, "headers": headers})
    await send({"type": "http.response.body", "body": body})
