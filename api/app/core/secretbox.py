"""Encrypts the outside-service keys an admin enters (docs/meetings.md, "Keys").

The encryption key is derived from PLANWISE_SECRET_KEY, so a copy of the database alone does
not reveal the keys. A full backup holds both the database and .env, so it does. Changing
PLANWISE_SECRET_KEY makes stored keys unreadable: `open_secret` then returns None and the
feature switches itself off until an admin enters the keys again.
"""

from __future__ import annotations

import base64
import hashlib
import hmac

from cryptography.fernet import Fernet, InvalidToken

_CONTEXT = b"planwise outside-service keys v1"


def _fernet(secret_key: str) -> Fernet:
    derived = hmac.new(secret_key.encode(), _CONTEXT, hashlib.sha256).digest()
    return Fernet(base64.urlsafe_b64encode(derived))


def seal_secret(secret_key: str, value: str) -> bytes:
    return _fernet(secret_key).encrypt(value.encode())


def open_secret(secret_key: str, sealed: bytes | None) -> str | None:
    if not sealed:
        return None
    try:
        return _fernet(secret_key).decrypt(bytes(sealed)).decode()
    except (InvalidToken, ValueError):
        return None
