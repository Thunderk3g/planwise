from __future__ import annotations

import asyncio
from collections.abc import Iterator

import pytest
from fastapi import FastAPI, Request
from fastapi.responses import PlainTextResponse
from fastapi.testclient import TestClient

from app.core.middleware import BodyLimitMiddleware, PayloadTooLarge
from app.main import create_app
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


@pytest.fixture
def small_limit_app() -> FastAPI:
    app = create_app(make_settings(body_limit_bytes=100, upload_body_limit_bytes=1000))

    @app.post("/api/v1/_test/echo-size")
    async def echo_size(request: Request) -> dict[str, int]:
        return {"size": len(await request.body())}

    @app.post("/api/v1/projects/{key}/uploads")
    async def upload(key: str, request: Request) -> dict[str, int]:
        return {"size": len(await request.body())}

    @app.get("/api/v1/_test/own-csp")
    def own_csp() -> PlainTextResponse:
        return PlainTextResponse("x", headers={"Content-Security-Policy": "sandbox"})

    return app


@pytest.fixture
def small_client(small_limit_app: FastAPI) -> Iterator[TestClient]:
    with TestClient(small_limit_app) as client:
        yield client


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


def test_upload_route_has_larger_limit(small_client: TestClient) -> None:
    assert small_client.post("/api/v1/projects/MKT/uploads", content=b"x" * 900).json() == {
        "size": 900
    }
    assert small_client.post("/api/v1/projects/MKT/uploads", content=b"x" * 1001).status_code == 413
    # The larger limit applies only to POST on the exact upload path.
    assert (
        small_client.post("/api/v1/projects/MKT/uploads/x", content=b"x" * 900).status_code == 413
    )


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
