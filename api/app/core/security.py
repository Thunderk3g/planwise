"""Passwords (argon2id), random tokens and CSRF tokens (architecture.md 4.2)."""

from __future__ import annotations

import contextlib
import hashlib
import hmac
import secrets
import threading
import uuid

from argon2 import PasswordHasher, Type
from argon2.exceptions import InvalidHashError, VerificationError, VerifyMismatchError

from app.core.errors import AppError

MIN_PASSWORD_LENGTH = 10
MAX_PASSWORD_LENGTH = 200

# m=64 MiB, t=3, p=2 (architecture.md 4.2). At most 2 hashes at a time per process, so
# a burst of sign-ins cannot exhaust the API container's memory.
_PRODUCTION = PasswordHasher(time_cost=3, memory_cost=65536, parallelism=2, type=Type.ID)
_FAST = PasswordHasher(time_cost=1, memory_cost=1024, parallelism=1, type=Type.ID)
_slots = threading.BoundedSemaphore(2)
_state = {"hasher": _PRODUCTION, "dummy": ""}


def use_fast_hashing(enabled: bool) -> None:
    """Tests only (Settings.fast_password_hashing)."""
    _state["hasher"] = _FAST if enabled else _PRODUCTION
    _state["dummy"] = ""


def _hasher() -> PasswordHasher:
    return _state["hasher"]  # type: ignore[return-value]


def check_password_rules(password: str, *, email: str | None = None) -> None:
    problem = None
    if len(password) < MIN_PASSWORD_LENGTH:
        problem = f"Use at least {MIN_PASSWORD_LENGTH} characters."
    elif len(password) > MAX_PASSWORD_LENGTH:
        problem = f"Use at most {MAX_PASSWORD_LENGTH} characters."
    elif email and password.strip().lower() == email.strip().lower():
        problem = "Don't use your email address as your password."
    if problem:
        raise AppError(
            "validation_failed",
            message=problem,
            details={"fields": [{"field": "password", "problem": problem}]},
        )


def hash_password(password: str) -> str:
    with _slots:
        return _hasher().hash(password)


def verify_password(password_hash: str | None, password: str) -> bool:
    """Constant work whether or not the account exists (pass None for unknown accounts)."""
    with _slots:
        if password_hash is None:
            if not _state["dummy"]:
                _state["dummy"] = _hasher().hash(secrets.token_hex(16))
            password_hash = str(_state["dummy"])
            with contextlib.suppress(VerifyMismatchError, InvalidHashError, VerificationError):
                _hasher().verify(password_hash, password)
            return False
        try:
            return _hasher().verify(password_hash, password)
        except (VerifyMismatchError, InvalidHashError, VerificationError):
            return False


def needs_rehash(password_hash: str) -> bool:
    try:
        return _hasher().check_needs_rehash(password_hash)
    except InvalidHashError:
        return True


def new_token() -> str:
    """256 random bits, URL-safe."""
    return secrets.token_urlsafe(32)


def hash_token(token: str) -> bytes:
    return hashlib.sha256(token.encode("utf-8")).digest()


def csrf_token(secret: str, session_id: uuid.UUID) -> str:
    return hmac.new(secret.encode(), b"csrf:" + session_id.bytes, hashlib.sha256).hexdigest()


def csrf_matches(secret: str, session_id: uuid.UUID, presented: str | None) -> bool:
    if not presented:
        return False
    return hmac.compare_digest(csrf_token(secret, session_id), presented)
