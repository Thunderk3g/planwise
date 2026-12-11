"""/api/v1/auth: sign in and out, the current session, invites and password resets."""

from __future__ import annotations

from typing import Any

from fastapi import APIRouter, BackgroundTasks, Depends, Request, Response
from pydantic import BaseModel, Field
from sqlalchemy.orm import Session

from app.authz import Ctx, get_db, require
from app.config import Settings
from app.core.mail import send_one
from app.core.ratelimit import RateLimiter
from app.core.session import ABSOLUTE_TIMEOUT, clear_session_cookie, session_cookie
from app.core.text import valid_ip
from app.services import auth as service

router = APIRouter(prefix="/auth", tags=["auth"])
DB = Depends(get_db, scope="function")


class LoginIn(BaseModel):
    email: str = Field(max_length=254)
    password: str = Field(max_length=200)


class TokenIn(BaseModel):
    token: str = Field(min_length=10, max_length=200)


class AcceptIn(TokenIn):
    display_name: str = Field(max_length=80)
    password: str = Field(max_length=200)


class ResetRequestIn(BaseModel):
    email: str = Field(max_length=254)


class ResetCompleteIn(TokenIn):
    password: str = Field(max_length=200)


class ChangePasswordIn(BaseModel):
    current_password: str = Field(max_length=200)
    new_password: str = Field(max_length=200)


def _settings(request: Request) -> Settings:
    return request.app.state.settings


def _limiter(request: Request) -> RateLimiter:
    return request.app.state.limiter


def _client(request: Request) -> tuple[str | None, str | None]:
    host = request.client.host if request.client else None
    return valid_ip(host), request.headers.get("user-agent")


def _signed_in(
    response: Response, db: Session, settings: Settings, sign_in: service.SignIn
) -> dict[str, Any]:
    response.headers.append(
        "set-cookie",
        session_cookie(
            sign_in.token,
            max_age=int(ABSOLUTE_TIMEOUT.total_seconds()),
            plain_http=settings.plain_http,
        ),
    )
    body = service.me(db, settings, service.actor_for(sign_in))
    # Give the database connection back now, in the thread that did the work. Otherwise it is
    # held until the answer has been checked and the request torn down, and each of those
    # steps waits for a free worker thread. In a wave of sign-ins every thread is waiting for
    # one of the two password-hash slots, so finished sign-ins kept all the connections and
    # the next ones failed with "no free database connection".
    db.commit()
    return body


@router.post("/login")
def login(body: LoginIn, request: Request, response: Response, db: Session = DB) -> dict[str, Any]:
    ip, agent = _client(request)
    settings = _settings(request)
    sign_in = service.login(db, _limiter(request), settings, body.email, body.password, ip, agent)
    return _signed_in(response, db, settings, sign_in)


@router.post("/logout", status_code=204)
def logout(request: Request, response: Response, ctx: Ctx = require("auth.logout")) -> Response:
    service.logout(ctx.db, ctx.actor)
    response.headers.append(
        "set-cookie", clear_session_cookie(plain_http=_settings(request).plain_http)
    )
    response.status_code = 204
    return response


@router.get("/me")
def me(request: Request, ctx: Ctx = require("auth.me")) -> dict[str, Any]:
    return service.me(ctx.db, _settings(request), ctx.actor)


@router.get("/session")
def session_deadlines(ctx: Ctx = require("auth.session")) -> dict[str, str]:
    """Current deadlines. A GET, so it never extends the session."""
    return service.session_deadlines(ctx.actor)


@router.post("/activity")
def activity(ctx: Ctx = require("auth.activity")) -> dict[str, str]:
    """Sent by the browser while someone is active; the middleware records the activity."""
    return service.session_deadlines(ctx.actor)


@router.post("/password", status_code=204)
def change_password(body: ChangePasswordIn, ctx: Ctx = require("auth.change_password")) -> Response:
    service.change_password(
        ctx.db, ctx.request.app.state.limiter, ctx.actor, body.current_password, body.new_password
    )
    return Response(status_code=204)


@router.post("/invites/inspect")
def inspect_invite(body: TokenIn, db: Session = DB) -> dict[str, Any]:
    return service.inspect_invite(db, body.token)


@router.post("/invites/accept")
def accept_invite(
    body: AcceptIn, request: Request, response: Response, db: Session = DB
) -> dict[str, Any]:
    ip, agent = _client(request)
    sign_in = service.accept_invite(db, body.token, body.display_name, body.password, ip, agent)
    return _signed_in(response, db, _settings(request), sign_in)


@router.post("/password-reset/request", status_code=202)
def request_reset(
    body: ResetRequestIn, request: Request, background: BackgroundTasks, db: Session = DB
) -> dict[str, str]:
    settings = _settings(request)
    result = service.request_reset(db, settings, _limiter(request), body.email)
    if result is not None:
        user, link = result
        background.add_task(
            send_one,
            settings,
            user.email,
            "Reset your Planwise password",
            f"Hello {user.display_name},\n\nSomeone (hopefully you) asked to reset your Planwise "
            f"password. Open this link within 24 hours to choose a new one:\n\n{link}\n\n"
            "If you didn't ask for this, you can ignore this email.",
        )
    return {
        "message": "If that email belongs to a Planwise account and email is set up, a reset link "
        "is on its way. Otherwise, ask a Planwise admin for a reset link."
    }


@router.post("/password-reset/complete")
def complete_reset(
    body: ResetCompleteIn,
    request: Request,
    response: Response,
    background: BackgroundTasks,
    db: Session = DB,
) -> dict[str, Any]:
    ip, agent = _client(request)
    settings = _settings(request)
    sign_in = service.complete_reset(db, body.token, body.password, ip, agent)
    background.add_task(
        send_one,
        settings,
        sign_in.user.email,
        "Your Planwise password was changed",
        f"Hello {sign_in.user.display_name},\n\nYour Planwise password was just changed and you "
        "were signed out everywhere else. If this wasn't you, tell your Planwise admin now.",
    )
    return _signed_in(response, db, settings, sign_in)
