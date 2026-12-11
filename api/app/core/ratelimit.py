"""Rate limits and sign-in locks, counted in Valkey (architecture.md 4.3).

Sign-in fails closed (503) when Valkey is unreachable; write limits fail open.
"""

from __future__ import annotations

import logging
import time
from dataclasses import dataclass

from redis import Redis
from redis.exceptions import RedisError

from app.core.errors import AppError

logger = logging.getLogger("planwise.ratelimit")

ACCOUNT_FAILURES = 5  # failed sign-ins per account ...
ACCOUNT_WINDOW = 15 * 60  # ... within 15 minutes lock the account for 15 minutes
IP_FAILURES = 30  # failed sign-ins from one address in 15 minutes before it must wait
IP_WAIT = 60
WRITES_PER_MINUTE = 120  # per person; normal use never gets close
# One part of a meeting recording is one request under 1 MB, and a long recording is
# hundreds of them sent back to back. Counted against the limit above, an upload was held to
# 120 parts a minute and every other change by the same person was refused meanwhile.
# Parts therefore have their own, wider limit and do not use up the ordinary one.
RECORDING_PARTS_PER_MINUTE = 1200


@dataclass(frozen=True)
class Lock:
    until_epoch: int


class RateLimiter:
    def __init__(self, url: str) -> None:
        self.redis = Redis.from_url(url, socket_timeout=1, socket_connect_timeout=1)

    @staticmethod
    def _unavailable(exc: Exception) -> AppError:
        logger.error("valkey unavailable for sign-in limits", extra={"error": str(exc)})
        return AppError("service_unavailable")

    # --- sign-in --------------------------------------------------------------------
    def check_login_allowed(self, email: str, ip: str | None) -> None:
        """Raise account_locked / rate_limited before the password is checked."""
        email = email.strip().lower()
        try:
            lock_ttl = int(self.redis.ttl(f"login:lock:{email}"))
            ip_count = int(self.redis.get(f"login:ipfail:{ip}") or 0) if ip else 0
            ip_ttl = int(self.redis.ttl(f"login:ipfail:{ip}")) if ip_count >= IP_FAILURES else 0
        except RedisError as exc:
            raise self._unavailable(exc) from exc
        if lock_ttl > 0:
            raise AppError(
                "account_locked",
                details={"retry_at_epoch": int(time.time()) + lock_ttl},
                headers={"Retry-After": str(lock_ttl)},
            )
        if ip_count >= IP_FAILURES:
            wait = max(ip_ttl, 1) if ip_ttl > 0 else IP_WAIT
            raise AppError("rate_limited", headers={"Retry-After": str(min(wait, IP_WAIT))})

    def record_login_failure(self, email: str, ip: str | None) -> bool:
        """Count a failure. Returns True when this failure locked the account."""
        email = email.strip().lower()
        try:
            pipe = self.redis.pipeline()
            pipe.incr(f"login:fail:{email}")
            pipe.expire(f"login:fail:{email}", ACCOUNT_WINDOW, nx=True)
            if ip:
                pipe.incr(f"login:ipfail:{ip}")
                pipe.expire(f"login:ipfail:{ip}", ACCOUNT_WINDOW, nx=True)
            failures = int(pipe.execute()[0])
            if failures >= ACCOUNT_FAILURES:
                self.redis.set(f"login:lock:{email}", "1", ex=ACCOUNT_WINDOW)
                self.redis.delete(f"login:fail:{email}")
                return True
        except RedisError as exc:
            raise self._unavailable(exc) from exc
        return False

    def record_login_success(self, email: str) -> None:
        try:
            self.redis.delete(f"login:fail:{email.strip().lower()}")
        except RedisError:
            logger.warning("could not reset sign-in failures")

    def clear_lock(self, email: str) -> None:
        email = email.strip().lower()
        try:
            self.redis.delete(f"login:lock:{email}", f"login:fail:{email}")
        except RedisError as exc:
            raise self._unavailable(exc) from exc

    def is_locked(self, email: str) -> bool:
        try:
            return bool(self.redis.exists(f"login:lock:{email.strip().lower()}"))
        except RedisError:
            return False

    # --- generic counters ------------------------------------------------------------
    def hit(self, key: str, limit: int, window: int, *, fail_open: bool = True) -> int:
        """Count one event; returns seconds to wait (0 when allowed)."""
        bucket = int(time.time() // window)
        full_key = f"rl:{key}:{bucket}"
        try:
            pipe = self.redis.pipeline()
            pipe.incr(full_key)
            pipe.expire(full_key, window + 1, nx=True)
            count = int(pipe.execute()[0])
        except RedisError as exc:
            if fail_open:
                return 0
            raise self._unavailable(exc) from exc
        if count > limit:
            return max(1, window - int(time.time()) % window)
        return 0

    def check_write(self, user_id: str) -> int:
        return self.hit(f"write:{user_id}", WRITES_PER_MINUTE, 60, fail_open=True)

    def check_recording_part(self, user_id: str) -> int:
        return self.hit(f"part:{user_id}", RECORDING_PARTS_PER_MINUTE, 60, fail_open=True)

    # --- requests that must not be carried out twice ----------------------------------
    def recall(self, key: str) -> str | None:
        """What an earlier request with this key produced, while it is remembered. With Valkey
        away nothing is recalled and the request is carried out, like the write limit."""
        try:
            value = self.redis.get(f"once:{key}")
        except RedisError:
            return None
        return value.decode() if value else None

    def remember(self, key: str, value: str, seconds: int) -> None:
        try:
            self.redis.set(f"once:{key}", value, ex=seconds)
        except RedisError as exc:
            logger.warning("valkey unavailable, request id not kept", extra={"error": str(exc)})

    def ping(self) -> bool:
        try:
            return bool(self.redis.ping())
        except RedisError:
            return False

    def close(self) -> None:
        self.redis.close()
