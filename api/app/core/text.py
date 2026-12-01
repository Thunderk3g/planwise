"""Text normalisation for storage and search (architecture.md 7, G9)."""

from __future__ import annotations

import ipaddress
import re
import unicodedata

ZERO_WIDTH = {0x200C: None, 0x200D: None}
DEVANAGARI_DIGITS = str.maketrans("०१२३४५६७८९", "0123456789")
ISSUE_KEY_RE = re.compile(r"^\s*([A-Za-z][A-Za-z0-9]{1,9})-(\d{1,9})\s*$")


def clean(value: str) -> str:
    """Stored text: NFC, no NUL characters, Windows line endings made plain."""
    return unicodedata.normalize("NFC", value).replace("\x00", "").replace("\r\n", "\n")


def clean_line(value: str) -> str:
    return " ".join(clean(value).split())


def for_search(value: str) -> str:
    """Indexed text and queries: NFC with zero-width joiners removed."""
    return unicodedata.normalize("NFC", value).translate(ZERO_WIDTH)


def parse_issue_key(value: str) -> tuple[str, int] | None:
    """'mkt-४२' -> ('MKT', 42). Case does not matter; Devanagari digits are converted."""
    match = ISSUE_KEY_RE.match(value.translate(DEVANAGARI_DIGITS))
    if not match:
        return None
    return match.group(1).upper(), int(match.group(2))


def escape_like(value: str) -> str:
    return value.replace("\\", "\\\\").replace("%", r"\%").replace("_", r"\_")


def valid_ip(host: str | None) -> str | None:
    """The client address if it is a real IP (test clients use names)."""
    if not host:
        return None
    try:
        return str(ipaddress.ip_address(host))
    except ValueError:
        return None
