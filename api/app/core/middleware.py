"""Pure ASGI middleware: request IDs, body-size limits, API security headers and the licence.

These run before FastAPI reads the request body (B3).
"""

from __future__ import annotations

import json
import logging
import re
import uuid
from collections.abc import Awaitable, Callable, MutableMapping
from datetime import tzinfo
from typing import Any

from sqlalchemy.exc import TimeoutError as PoolTimeout

from app import licence
from app.core.errors import CATALOGUE, AppError, error_body
from app.logging import request_id_var

logger = logging.getLogger("planwise.errors")

Scope = MutableMapping[str, Any]
Message = MutableMapping[str, Any]
Receive = Callable[[], Awaitable[Message]]
Send = Callable[[Message], Awaitable[None]]
ASGIApp = Callable[[Scope, Receive, Send], Awaitable[None]]

# Sent with "busy" answers: long enough for a burst to drain, short enough to feel like a pause.
BUSY_RETRY_SECONDS = 5

_REQUEST_ID_RE = re.compile(r"[A-Za-z0-9._-]{8,64}")
UPLOAD_PATH_RE = re.compile(r"/api/v1/(?:projects|portal/desks)/[^/]+/uploads")

API_SECURITY_HEADERS: tuple[tuple[bytes, bytes], ...] = (
    (b"content-security-policy", b"default-src 'none'; frame-ancestors 'none'"),
    (b"cache-control", b"no-store"),
    (b"x-content-type-options", b"nosniff"),
    (b"x-built-by", b"Wisp-tech"),  # the builder's credit; see NOTICE
)


def _header(scope: Scope, name: bytes) -> bytes | None:
    for key, value in scope.get("headers", []):
        if key == name:
            return value
    return None


class RequestIdMiddleware:
    """Use Caddy's X-Request-ID when it looks valid; otherwise make one. Echo it back."""

    def __init__(self, app: ASGIApp) -> None:
        self.app = app

    async def __call__(self, scope: Scope, receive: Receive, send: Send) -> None:
        if scope["type"] != "http":
            await self.app(scope, receive, send)
            return
        raw = _header(scope, b"x-request-id")
        incoming = raw.decode("latin-1") if raw else ""
        request_id = incoming if _REQUEST_ID_RE.fullmatch(incoming) else uuid.uuid4().hex
        token = request_id_var.set(request_id)
        started = False

        async def send_with_id(message: Message) -> None:
            nonlocal started
            if message["type"] == "http.response.start":
                started = True
                headers = [(k, v) for k, v in message.get("headers", []) if k != b"x-request-id"]
                headers.append((b"x-request-id", request_id.encode("latin-1")))
                message["headers"] = headers
            await send(message)

        try:
            await self.app(scope, receive, send_with_id)
        except PoolTimeout:
            # Every database connection stayed busy for the whole wait: the server has more
            # work than it can do. Say so (503, try again shortly), not "something broke".
            logger.warning(
                "no free database connection",
                extra={"method": scope.get("method"), "path": scope.get("path")},
            )
            if started:
                raise
            await _send_json(send_with_id, "service_unavailable", retry_after=BUSY_RETRY_SECONDS)
        except Exception:
            # Unhandled errors are answered here, while the request ID is still known.
            logger.exception(
                "unhandled error", extra={"method": scope.get("method"), "path": scope.get("path")}
            )
            if started:
                raise
            await _send_json(send_with_id, "internal_error")
        finally:
            request_id_var.reset(token)


class PayloadTooLarge(AppError):
    def __init__(self) -> None:
        super().__init__("payload_too_large")


class BodyLimitMiddleware:
    """Reject bodies over the limit, by Content-Length and while streaming."""

    def __init__(self, app: ASGIApp, *, default_limit: int, upload_limit: int) -> None:
        self.app = app
        self.default_limit = default_limit
        self.upload_limit = upload_limit

    def limit_for(self, scope: Scope) -> int:
        if scope.get("method") == "POST" and UPLOAD_PATH_RE.fullmatch(scope.get("path", "")):
            return self.upload_limit
        return self.default_limit

    async def __call__(self, scope: Scope, receive: Receive, send: Send) -> None:
        if scope["type"] != "http":
            await self.app(scope, receive, send)
            return
        limit = self.limit_for(scope)
        declared = _header(scope, b"content-length")
        if declared is not None:
            try:
                too_large = int(declared) > limit
            except ValueError:
                too_large = False
            if too_large:
                await _send_json(send, "payload_too_large")
                return

        received = 0

        async def limited_receive() -> Message:
            nonlocal received
            message = await receive()
            if message["type"] == "http.request":
                received += len(message.get("body", b""))
                if received > limit:
                    raise PayloadTooLarge()
            return message

        await self.app(scope, limited_receive, send)


class SecurityHeadersMiddleware:
    """Strict headers on every API response; a route may set its own CSP (e.g. attachments)."""

    def __init__(self, app: ASGIApp) -> None:
        self.app = app

    async def __call__(self, scope: Scope, receive: Receive, send: Send) -> None:
        if scope["type"] != "http":
            await self.app(scope, receive, send)
            return

        async def send_with_headers(message: Message) -> None:
            if message["type"] == "http.response.start":
                headers = list(message.get("headers", []))
                present = {k.lower() for k, _ in headers}
                headers.extend((k, v) for k, v in API_SECURITY_HEADERS if k not in present)
                message["headers"] = headers
            await send(message)

        await self.app(scope, receive, send_with_headers)


READS = frozenset({"GET", "HEAD", "OPTIONS"})


class LicenceMiddleware:
    """Once the licence has ended (app.licence), refuses every change through the API, so
    Planwise is read-only. Sign-in, sign-out, passwords and notifications stay open."""

    def __init__(self, app: ASGIApp, *, tz: tzinfo, prefix: str) -> None:
        self.app = app
        self.tz = tz
        self.prefix = prefix

    async def __call__(self, scope: Scope, receive: Receive, send: Send) -> None:
        if scope["type"] == "http" and scope["method"] not in READS:
            path: str = scope["path"]
            if (
                path.startswith(self.prefix)
                and licence.expired(self.tz)
                and not licence.write_allowed(path[len(self.prefix) :])
            ):
                await _send_json(send, "licence_ended")
                return
        await self.app(scope, receive, send)


async def _send_json(send: Send, code: str, *, retry_after: int | None = None) -> None:
    spec = CATALOGUE[code]
    body = json.dumps(error_body(code, spec.message)).encode()
    headers = [
        (b"content-type", b"application/json"),
        (b"content-length", str(len(body)).encode()),
        (b"connection", b"close"),
    ]
    if retry_after is not None:
        headers.append((b"retry-after", str(retry_after).encode()))
    await send({"type": "http.response.start", "status": spec.status, "headers": headers})
    await send({"type": "http.response.body", "body": body})
