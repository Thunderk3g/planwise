"""One place that builds HTTP clients for outside calls, so tests can swap the transport."""

from __future__ import annotations

import functools
import ssl
from pathlib import Path

import httpx2

# Extra certificate authorities to trust, as .crt or .pem files (docs/meetings.md). Needed
# where the company network inspects HTTPS and re-signs it with the company's own authority.
EXTRA_CA_DIR = Path("/etc/planwise/ca")

# Tests set this to an httpx2.MockTransport. In production it stays None.
TRANSPORT: httpx2.BaseTransport | None = None


class ProviderError(Exception):
    """An outside service refused or failed. `code` is one of:
    key_rejected, no_credit, bad_model, rate_limited, unreachable, untrusted, bad_request,
    refused, too_long, bad_output."""

    RETRYABLE = frozenset({"rate_limited", "unreachable"})

    def __init__(self, code: str, message: str) -> None:
        super().__init__(message)
        self.code = code
        self.message = message

    @property
    def retryable(self) -> bool:
        return self.code in self.RETRYABLE


MESSAGES = {
    "key_rejected": "The service rejected the key. Ask a Planwise admin to replace it "
    "in Admin, Meetings and AI.",
    "no_credit": "The account for this key has no credit or quota left.",
    "bad_model": "The service does not know this model name. Ask a Planwise admin to check "
    "it in Admin, Meetings and AI.",
    "rate_limited": "The service is limiting requests right now. Try again in a few minutes.",
    "unreachable": "Planwise could not reach the service. Check the server's internet access.",
    "untrusted": "The connection to the service is not trusted: its certificate is signed by "
    "an authority this server does not know. If your network inspects HTTPS traffic, add its "
    "certificate to deploy/ca on the server (docs/meetings.md).",
    "refused": "The AI service declined to process this text.",
    "too_long": "This is too long for the chosen AI model.",
    "bad_output": "The AI service returned an answer Planwise could not read.",
}


@functools.cache
def trust(extra: Path = EXTRA_CA_DIR) -> ssl.SSLContext:
    """The usual public authorities, plus any certificate files the admin put in deploy/ca."""
    context = httpx2.create_ssl_context()
    if extra.is_dir():
        for file in sorted(extra.iterdir()):
            if file.suffix.lower() in (".crt", ".pem", ".cer"):
                context.load_verify_locations(cafile=str(file))
    return context


def client(timeout: float) -> httpx2.Client:
    """No redirects: a call goes to the fixed host or it fails."""
    if TRANSPORT is not None:
        return httpx2.Client(timeout=timeout, follow_redirects=False, transport=TRANSPORT)
    return httpx2.Client(timeout=timeout, follow_redirects=False, verify=trust())


def connection_error(error: BaseException) -> ProviderError:
    """Why a call never got an answer: an untrusted certificate is named, because waiting
    and trying again does not fix it."""
    seen: BaseException | None = error
    while seen is not None:
        if "CERTIFICATE_VERIFY_FAILED" in str(seen):
            return ProviderError("untrusted", MESSAGES["untrusted"])
        seen = seen.__cause__ or seen.__context__
    return ProviderError("unreachable", MESSAGES["unreachable"])


def scrub(text: str, secret: str) -> str:
    """Vendor error text, safe to store and show: one line, short, never the key."""
    cleaned = " ".join(str(text).split())
    if secret:
        cleaned = cleaned.replace(secret, "[key]")
    return cleaned[:300]


def error_for_status(status: int, detail: str, secret: str) -> ProviderError:
    lowered = detail.lower()
    if status in (401, 403):
        return ProviderError("key_rejected", MESSAGES["key_rejected"])
    if status == 402 or "quota" in lowered or "credit" in lowered or "billing" in lowered:
        return ProviderError("no_credit", MESSAGES["no_credit"])
    if status == 404:
        return ProviderError("bad_model", MESSAGES["bad_model"])
    if status == 429:
        return ProviderError("rate_limited", MESSAGES["rate_limited"])
    if status >= 500:
        return ProviderError("unreachable", MESSAGES["unreachable"])
    return ProviderError("bad_request", f"The service refused the request: {scrub(detail, secret)}")


def vendor_detail(response: httpx2.Response) -> str:
    try:
        body = response.json()
    except ValueError:
        return response.text[:300]
    error = body.get("error") if isinstance(body, dict) else None
    if isinstance(error, dict):
        return str(error.get("message") or error)
    if isinstance(body, dict) and body.get("message"):
        return str(body["message"])
    return str(error or body)[:300]
