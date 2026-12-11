from __future__ import annotations

import asyncio
import re
from collections.abc import Iterator
from pathlib import Path

import pytest
from fastapi import FastAPI, Request
from fastapi.responses import PlainTextResponse
from fastapi.testclient import TestClient

from app.config import DEFAULT_BODY_LIMIT_BYTES, UPLOAD_LIMIT_BYTES, Settings
from app.core.middleware import UPLOAD_PATH_RE, BodyLimitMiddleware, PayloadTooLarge
from app.main import create_app
from app.services.attachments import MAX_FILE_BYTES
from app.services.meetings import PART_LIMIT_BYTES
from tests.conftest import make_settings


def test_request_id_generated(client: TestClient) -> None:
    response = client.get("/api/v1/health")
    request_id = response.headers["x-request-id"]
    assert len(request_id) == 32
    assert int(request_id, 16) >= 0


def test_valid_request_id_is_kept(client: TestClient) -> None:
    rid = "3f2b8c1e-9a4d-4e2f-8b6a-1c2d3e4f5a6b"
    response = client.get("/api/v1/health", headers={"X-Request-ID": rid})
    assert response.headers["x-request-id"] == rid


def test_invalid_request_id_is_replaced(client: TestClient) -> None:
    response = client.get("/api/v1/health", headers={"X-Request-ID": "bad id <script>"})
    assert response.headers["x-request-id"] != "bad id <script>"
    assert len(response.headers["x-request-id"]) == 32


def test_api_security_headers(client: TestClient) -> None:
    response = client.get("/api/v1/health")
    assert (
        response.headers["content-security-policy"] == "default-src 'none'; frame-ancestors 'none'"
    )
    assert response.headers["cache-control"] == "no-store"
    assert response.headers["x-content-type-options"] == "nosniff"


def test_builder_credit_on_every_response_and_email(client: TestClient, settings: Settings) -> None:
    """The Wisp-tech credit is part of Planwise (see NOTICE)."""
    from app.core.mail import build_message

    assert client.get("/api/v1/health").headers["x-built-by"] == "Wisp-tech"
    message = build_message(settings, "a@example.com", "Hello", "Body")
    assert "Sent by Planwise, built by Wisp-tech." in message.get_content()


@pytest.fixture
def small_limit_app() -> FastAPI:
    app = create_app(make_settings(body_limit_bytes=100, upload_body_limit_bytes=1000))

    @app.post("/api/v1/_test/echo-size")
    async def echo_size(request: Request) -> dict[str, int]:
        return {"size": len(await request.body())}

    @app.get("/api/v1/_test/own-csp")
    def own_csp() -> PlainTextResponse:
        return PlainTextResponse("x", headers={"Content-Security-Policy": "sandbox"})

    return app


@pytest.fixture
def small_client(small_limit_app: FastAPI, authed) -> TestClient:
    return authed(small_limit_app)


def test_body_under_limit_passes(small_client: TestClient) -> None:
    response = small_client.post("/api/v1/_test/echo-size", content=b"x" * 100)
    assert response.json() == {"size": 100}


def test_body_over_limit_rejected_by_content_length(small_client: TestClient) -> None:
    response = small_client.post("/api/v1/_test/echo-size", content=b"x" * 101)
    assert response.status_code == 413
    assert response.json()["error"]["code"] == "payload_too_large"


def test_streamed_body_over_limit_rejected(small_client: TestClient) -> None:
    def chunks() -> Iterator[bytes]:
        for _ in range(5):
            yield b"x" * 40

    response = small_client.post("/api/v1/_test/echo-size", content=chunks())
    assert response.status_code == 413
    assert response.json()["error"]["code"] == "payload_too_large"


def test_upload_route_has_larger_limit() -> None:
    """The middleware alone, around an app that echoes the body size on every path."""

    async def echo(scope, receive, send) -> None:  # type: ignore[no-untyped-def]
        size = 0
        while True:
            message = await receive()
            size += len(message.get("body", b""))
            if not message.get("more_body"):
                break
        body = str(size).encode()
        await send({"type": "http.response.start", "status": 200, "headers": []})
        await send({"type": "http.response.body", "body": body})

    client = TestClient(BodyLimitMiddleware(echo, default_limit=100, upload_limit=1000))
    assert client.post("/api/v1/projects/MKT/uploads", content=b"x" * 900).text == "900"
    assert client.post("/api/v1/projects/MKT/uploads", content=b"x" * 1001).status_code == 413
    # The larger limit applies only to POST on the exact upload path.
    assert client.post("/api/v1/projects/MKT/uploads/x", content=b"x" * 900).status_code == 413
    assert client.put("/api/v1/projects/MKT/uploads", content=b"x" * 900).status_code == 413
    # The help portal's upload route takes a file of the same size.
    assert client.post("/api/v1/portal/desks/IT/uploads", content=b"x" * 900).text == "900"
    assert client.post("/api/v1/portal/desks/IT/uploads", content=b"x" * 1001).status_code == 413
    assert client.post("/api/v1/portal/desks/IT/tickets", content=b"x" * 900).status_code == 413


def test_the_proxy_applies_the_same_request_sizes_to_the_same_routes() -> None:
    """deploy/caddy/common.caddy against the API's own limits. A route that takes a file
    and is missing from the proxy's rule is cut off at 1 MB there, whatever the API allows."""
    caddy = Path(__file__).resolve().parents[2] / "deploy" / "caddy" / "common.caddy"
    if not caddy.exists():  # the test image holds api/ only
        pytest.skip("deploy/caddy is not part of this checkout")
    rules = caddy.read_text(encoding="utf-8")
    upload = re.search(
        r"@upload \{\s+method POST\s+path_regexp upload (\S+)\s+\}\s+"
        r"handle @upload \{\s+request_body \{\s+max_size (\S+)\s+\}",
        rules,
    )
    assert upload is not None, "the @upload rule is no longer where this test looks for it"
    assert upload.group(1) == f"^{UPLOAD_PATH_RE.pattern}$"
    # Caddy reads "MB" as 1,000,000 bytes and "MiB" as 1,048,576: only the second matches.
    assert upload.group(2) == f"{UPLOAD_LIMIT_BYTES // (1024 * 1024)}MiB"
    assert UPLOAD_LIMIT_BYTES % (1024 * 1024) == 0
    assert UPLOAD_LIMIT_BYTES > MAX_FILE_BYTES
    others = re.findall(r"max_size (\S+)", rules)
    others.remove(upload.group(2))
    assert others and set(others) == {f"{DEFAULT_BODY_LIMIT_BYTES // (1024 * 1024)}MiB"}
    assert PART_LIMIT_BYTES <= DEFAULT_BODY_LIMIT_BYTES  # a meeting recording part


def test_route_may_set_its_own_csp(small_client: TestClient) -> None:
    response = small_client.get("/api/v1/_test/own-csp")
    assert response.headers["content-security-policy"] == "sandbox"
    assert response.headers["cache-control"] == "no-store"


def test_invalid_content_length_falls_back_to_counting() -> None:
    sent: list[dict] = []
    bodies = [
        {"type": "http.request", "body": b"x" * 60, "more_body": True},
        {"type": "http.request", "body": b"x" * 60, "more_body": False},
    ]

    async def receive() -> dict:
        return bodies.pop(0)

    async def send(message: dict) -> None:
        sent.append(message)

    async def inner(scope, receive, send) -> None:  # reads the whole body
        while True:
            message = await receive()
            if not message.get("more_body"):
                break

    middleware = BodyLimitMiddleware(inner, default_limit=100, upload_limit=1000)
    scope = {
        "type": "http",
        "method": "POST",
        "path": "/x",
        "headers": [(b"content-length", b"abc")],
    }
    with pytest.raises(PayloadTooLarge):
        asyncio.run(middleware(scope, receive, send))
