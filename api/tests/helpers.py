"""Test helpers: data factories and a signed-in API client."""

from __future__ import annotations

import uuid
from typing import Any

from fastapi import FastAPI
from fastapi.testclient import TestClient
from sqlalchemy import select
from sqlalchemy.orm import Session

from app.core.security import hash_password
from app.models import NotificationPref, Project, ProjectMember, Status, User
from app.services.projects import create_project

Response = Any  # httpx2 response from the Starlette TestClient
PASSWORD = "correct horse battery"


def make_user(
    db: Session,
    email: str,
    name: str | None = None,
    *,
    is_admin: bool = False,
    password: str = PASSWORD,
    account_type: str = "staff",
) -> User:
    user = User(
        email=email,
        display_name=name or email.split("@")[0].title(),
        password_hash=hash_password(password),
        is_admin=is_admin,
        account_type=account_type,
    )
    db.add(user)
    db.flush()
    db.add(NotificationPref(user_id=user.id))
    db.commit()
    return user


def make_project(
    db: Session, key: str, members: dict[User, str] | None = None, *, name: str | None = None
) -> Project:
    project = create_project(db, None, key, name or f"Project {key}")
    for user, role in (members or {}).items():
        db.add(ProjectMember(project_id=project.id, user_id=user.id, role=role))
    db.commit()
    return project


def statuses(db: Session, project: Project) -> dict[str, Status]:
    rows = db.scalars(select(Status).where(Status.project_id == project.id))
    return {s.name: s for s in rows}


class Api:
    """A browser-like client for one person: cookie jar plus CSRF token."""

    def __init__(self, app: FastAPI) -> None:
        self.client = TestClient(app, base_url="https://testserver")
        self.csrf: str | None = None
        self.user: dict[str, Any] | None = None

    def login(self, email: str, password: str = PASSWORD) -> Response:
        response = self.client.post(
            "/api/v1/auth/login", json={"email": email, "password": password}
        )
        if response.status_code == 200:
            self.csrf = response.json()["csrf_token"]
            self.user = response.json()["user"]
        return response

    def _headers(self, headers: dict[str, str] | None) -> dict[str, str]:
        merged = {"X-CSRF-Token": self.csrf} if self.csrf else {}
        merged.update(headers or {})
        return merged

    def request(self, method: str, path: str, **kwargs: Any) -> Response:
        kwargs["headers"] = self._headers(kwargs.get("headers"))
        return self.client.request(method, "/api/v1" + path, **kwargs)

    def get(self, path: str, **kwargs: Any) -> Response:
        return self.request("GET", path, **kwargs)

    def post(self, path: str, **kwargs: Any) -> Response:
        return self.request("POST", path, **kwargs)

    def patch(self, path: str, **kwargs: Any) -> Response:
        return self.request("PATCH", path, **kwargs)

    def put(self, path: str, **kwargs: Any) -> Response:
        return self.request("PUT", path, **kwargs)

    def delete(self, path: str, **kwargs: Any) -> Response:
        return self.request("DELETE", path, **kwargs)


def signed_in(app: FastAPI, user: User) -> Api:
    api = Api(app)
    response = api.login(user.email)
    assert response.status_code == 200, response.text
    return api


def error_code(response: Response) -> str:
    return response.json()["error"]["code"]


def random_id() -> str:
    return str(uuid.uuid4())


class RouteInfo:
    def __init__(self, path: str, methods: set[str], dependant: Any) -> None:
        self.path, self.methods, self.dependant = path, methods, dependant


def iter_routes(app: FastAPI) -> list[RouteInfo]:
    """Every API route with its full path (FastAPI 0.165 nests included routers)."""
    from fastapi.routing import APIRoute

    found: list[RouteInfo] = []

    def walk(candidates: list[Any]) -> None:
        for item in candidates:
            if hasattr(item, "effective_candidates"):
                walk(item.effective_candidates())
            elif (isinstance(item, APIRoute) or hasattr(item, "dependant")) and getattr(
                item, "dependant", None
            ) is not None:
                found.append(RouteInfo(item.path, set(item.methods or ()), item.dependant))

    walk(list(app.routes))
    return found
