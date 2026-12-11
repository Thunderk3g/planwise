from __future__ import annotations

import pytest
from fastapi import FastAPI
from fastapi.testclient import TestClient
from pydantic import BaseModel

from app.core.errors import AppError
from app.main import create_app
from tests.conftest import make_settings


def test_health_ok(client: TestClient) -> None:
    response = client.get("/api/v1/health")
    assert response.status_code == 200
    assert response.json() == {"status": "ok"}


def test_health_returns_503_when_database_unreachable() -> None:
    app = create_app(make_settings(postgres_port=1))
    with TestClient(app) as client:
        response = client.get("/api/v1/health")
    assert response.status_code == 503
    error = response.json()["error"]
    assert error["code"] == "service_unavailable"
    assert error["request_id"] == response.headers["x-request-id"]


def test_unknown_route_needs_sign_in_first(client: TestClient) -> None:
    assert client.get("/api/v1/does-not-exist").status_code == 401


def test_unknown_route_uses_error_envelope(app: FastAPI, authed) -> None:
    response = authed(app).get("/api/v1/does-not-exist")
    assert response.status_code == 404
    body = response.json()
    assert set(body) == {"error"}
    assert body["error"]["code"] == "not_found"
    assert body["error"]["message"]
    assert body["error"]["details"] == {}


def test_wrong_method(client: TestClient) -> None:
    response = client.post("/api/v1/health")
    assert response.status_code == 405
    assert response.json()["error"]["code"] == "method_not_allowed"


class _Payload(BaseModel):
    title: str
    points: int


@pytest.fixture
def app_with_test_routes(app: FastAPI) -> FastAPI:
    @app.post("/api/v1/_test/validate")
    def validate(payload: _Payload) -> dict[str, str]:
        return {"title": payload.title}

    @app.get("/api/v1/_test/boom")
    def boom() -> None:
        raise RuntimeError("secret internal detail")

    @app.get("/api/v1/_test/app-error")
    def app_error() -> None:
        raise AppError("bad_request", message="Custom text", details={"why": "testing"})

    return app


def test_validation_errors_list_fields(app_with_test_routes: FastAPI, authed) -> None:
    client = authed(app_with_test_routes)
    response = client.post("/api/v1/_test/validate", json={"title": "x", "points": "many"})
    assert response.status_code == 422
    error = response.json()["error"]
    assert error["code"] == "validation_failed"
    assert error["details"]["fields"][0]["field"] == "points"


def test_unhandled_error_hides_details(app_with_test_routes: FastAPI, authed) -> None:
    client = authed(app_with_test_routes, raise_server_exceptions=False)
    response = client.get("/api/v1/_test/boom")
    assert response.status_code == 500
    error = response.json()["error"]
    assert error["code"] == "internal_error"
    assert "secret" not in response.text
    assert error["request_id"]


def test_app_error_custom_message(app_with_test_routes: FastAPI, authed) -> None:
    response = authed(app_with_test_routes).get("/api/v1/_test/app-error")
    assert response.status_code == 400
    assert response.json()["error"] == {
        "code": "bad_request",
        "message": "Custom text",
        "details": {"why": "testing"},
        "request_id": response.headers["x-request-id"],
    }


def test_docs_hidden_outside_development(app: FastAPI, authed) -> None:
    client = authed(app)
    assert client.get("/api/v1/docs").status_code == 404
    assert client.get("/api/v1/openapi.json").status_code == 404


def test_docs_available_in_development() -> None:
    with TestClient(create_app(make_settings(planwise_env="development"))) as client:
        assert client.get("/api/v1/openapi.json").status_code == 200


def test_a_server_with_no_free_connection_says_it_is_busy(
    app: FastAPI, authed, monkeypatch: pytest.MonkeyPatch
) -> None:
    """All connections busy for the whole wait is overload, not a fault: 503 and "try again"
    for a signed-in page, and the same when the sign-in check itself cannot get one."""
    from sqlalchemy.exc import TimeoutError as PoolTimeout

    from app.authz import policy
    from app.db import POOL_WAIT_SECONDS

    assert app.state.db.engine.pool.timeout() == POOL_WAIT_SECONDS <= 10
    api = authed(app)
    assert api.get("/api/v1/projects").status_code == 200

    def busy(*_: object, **__: object) -> None:
        raise PoolTimeout("QueuePool limit of size 5 overflow 2 reached")

    with monkeypatch.context() as patch:
        patch.setattr(policy.Session, "execute", busy)
        response = api.get("/api/v1/projects")
    assert response.status_code == 503 and response.headers["retry-after"] == "5"
    error = response.json()["error"]
    assert error["code"] == "service_unavailable"
    assert error["request_id"] == response.headers["x-request-id"]
    assert api.get("/api/v1/projects").status_code == 200
