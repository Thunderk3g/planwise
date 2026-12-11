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
# An office shares one public address, so an address is never locked out (architecture.md 4.3).
# After IP_FAILURES failed sign-ins in 15 minutes the address is slowed down: for IP_WAIT
# seconds it may only sign in accounts that have signed in from it before (in the last
# KNOWN_DAYS), and the count starts again. Each further slow-down within the hour is twice as
# long, up to 15 minutes. So people at their usual place are never held up by a colleague's
# typing or a broken script, and trying one password on many accounts from one address
# (which has no such history) stays slow. Every account still locks after ACCOUNT_FAILURES.
IP_FAILURES = 30
IP_WAIT = 60
IP_STRIKE_WINDOW = 60 * 60
KNOWN_DAYS = 30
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
            pipe = self.redis.pipeline(transaction=False)
            pipe.ttl(f"login:lock:{email}")
            if ip:
                pipe.ttl(f"login:ipwait:{ip}")
                pipe.exists(f"login:known:{ip}:{email}")
            answers = pipe.execute()
        except RedisError as exc:
            raise self._unavailable(exc) from exc
        lock_ttl = int(answers[0])
        # A slowed-down address still signs in the people it knows.
        ip_wait = int(answers[1]) if ip and not answers[2] else 0
        if lock_ttl > 0:
            raise AppError(
                "account_locked",
                details={"retry_at_epoch": int(time.time()) + lock_ttl},
                headers={"Retry-After": str(lock_ttl)},
            )
        if ip_wait > 0:
            raise AppError("rate_limited", headers={"Retry-After": str(ip_wait)})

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
            counts = pipe.execute()
            failures = int(counts[0])
            if ip and int(counts[2]) >= IP_FAILURES:
                self._pause_address(ip)
            if failures >= ACCOUNT_FAILURES:
                self.redis.set(f"login:lock:{email}", "1", ex=ACCOUNT_WINDOW)
                self.redis.delete(f"login:fail:{email}")
                return True
        except RedisError as exc:
            raise self._unavailable(exc) from exc
        return False

    def _pause_address(self, ip: str) -> None:
        """Start this address's wait and its next count of failures."""
        pipe = self.redis.pipeline()
        pipe.incr(f"login:ipstrikes:{ip}")
        pipe.expire(f"login:ipstrikes:{ip}", IP_STRIKE_WINDOW, nx=True)
        strikes = int(pipe.execute()[0])
        wait = min(IP_WAIT * 2 ** min(strikes - 1, 10), ACCOUNT_WINDOW)
        self.redis.set(f"login:ipwait:{ip}", "1", ex=wait)
        self.redis.delete(f"login:ipfail:{ip}")

    def record_login_success(self, email: str, ip: str | None = None) -> None:
        """Forget the account's failures, and remember that it signs in from this address."""
        email = email.strip().lower()
        try:
            pipe = self.redis.pipeline(transaction=False)
            pipe.delete(f"login:fail:{email}")
            if ip:
                pipe.set(f"login:known:{ip}:{email}", "1", ex=KNOWN_DAYS * 24 * 3600)
            pipe.execute()
        except RedisError:
            logger.warning("could not reset sign-in failures")

    def clear_lock(self, email: str) -> None:
        email = email.strip().lower()
        try:
            self.redis.delete(f"login:lock:{email}", f"login:fail:{email}")
        except RedisError as exc:
            raise self._unavailable(exc) from exc

    def locked_emails(self, emails: list[str]) -> set[str]:
        """Which of these accounts are locked, in one round trip (the admin's list of people
        asked once per person)."""
        keys = sorted({email.strip().lower() for email in emails})
        if not keys:
            return set()
        try:
            pipe = self.redis.pipeline(transaction=False)
            for key in keys:
                pipe.exists(f"login:lock:{key}")
            return {key for key, found in zip(keys, pipe.execute(), strict=True) if found}
        except RedisError:
            return set()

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
