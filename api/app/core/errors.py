"""One error catalogue and one error format for the whole API (architecture.md 8, M17).

Every error response looks like:
    {"error": {"code": "...", "message": "...", "details": {...}, "request_id": "..."}}
`message` is plain English, safe to show to users, and says what to do next.
"""

from __future__ import annotations

from dataclasses import dataclass
from typing import Any

from fastapi import FastAPI, Request
from fastapi.exceptions import RequestValidationError
from fastapi.responses import JSONResponse
from starlette.exceptions import HTTPException as StarletteHTTPException

from app.licence import MAX_USERS
from app.logging import request_id_var


@dataclass(frozen=True)
class ErrorSpec:
    status: int
    message: str


NOT_FOUND_MESSAGE = (
    "We can't show this. It may not exist, or you may not be a member of this project. "
    "Ask the person who shared the link, or a Planwise admin, to add you."
)

CATALOGUE: dict[str, ErrorSpec] = {
    "bad_request": ErrorSpec(400, "Planwise couldn't understand that request."),
    "unauthenticated": ErrorSpec(401, "Please sign in to continue."),
    "session_expired_idle": ErrorSpec(
        401,
        "You were signed out after 30 minutes without activity. "
        "Sign in again; your unsaved text is kept.",
    ),
    "session_expired_absolute": ErrorSpec(
        401,
        "For security, Planwise signs you out after 8 hours. "
        "Sign in again; your unsaved text is kept.",
    ),
    "invalid_credentials": ErrorSpec(
        401, "That email and password don't match. Check them and try again."
    ),
    "forbidden": ErrorSpec(
        403, "You don't have permission to do that. Ask a project admin if you need access."
    ),
    "csrf_invalid": ErrorSpec(403, "This page is out of date. Reload the page and try again."),
    "not_found": ErrorSpec(404, NOT_FOUND_MESSAGE),
    "method_not_allowed": ErrorSpec(405, "That action isn't available here."),
    "conflict": ErrorSpec(409, "That clashes with something that already exists."),
    "edit_conflict": ErrorSpec(
        409,
        "Someone else changed this while you were editing. "
        "Your text is kept; choose which version to keep.",
    ),
    "project_archived": ErrorSpec(
        409, "This project is archived, so it can't be changed. A project admin can unarchive it."
    ),
    "feature_off": ErrorSpec(
        409,
        "Meetings and AI isn't set up on this server. A Planwise admin can add the keys "
        "in Admin, Meetings and AI.",
    ),
    "smtp_not_configured": ErrorSpec(
        409, "Email isn't set up on this server. Ask your Planwise admin to add SMTP settings."
    ),
    "invite_invalid": ErrorSpec(
        410, "This invite link has expired or was already used. Ask a Planwise admin for a new one."
    ),
    "reset_invalid": ErrorSpec(
        410, "This password reset link has expired or was already used. Request a new one."
    ),
    "file_missing": ErrorSpec(
        410, "This file isn't on the server any more (it was not in the last backup)."
    ),
    "payload_too_large": ErrorSpec(
        413, "That is too large. Files can be up to 25 MB; other requests up to 1 MB."
    ),
    "unsupported_file_type": ErrorSpec(
        415,
        "Planwise can't accept this kind of file. Allowed: images (PNG, JPEG, GIF, WebP), PDF, "
        "text, CSV, Word, Excel, PowerPoint, and OpenDocument text or spreadsheets.",
    ),
    "validation_failed": ErrorSpec(
        422, "Some of the information isn't valid. Check the highlighted fields and try again."
    ),
    "account_locked": ErrorSpec(
        429,
        "Too many failed sign-ins for this account. Try again later, "
        "or ask a Planwise admin to clear the lock.",
    ),
    "licence_ended": ErrorSpec(
        403,
        "The Planwise licence ended, so Planwise is read-only: you can view and export, but not "
        "change anything. Ask Wisp-tech to renew it.",
    ),
    "user_limit": ErrorSpec(
        409,
        f"Planwise is licensed for at most {MAX_USERS} people, and every place is taken. "
        "Deactivate someone who no longer needs Planwise, or cancel an open invite, to free a "
        "place.",
    ),
    "rate_limited": ErrorSpec(429, "You're doing that too often. Wait a moment and try again."),
    "upload_cap": ErrorSpec(
        429, "You've reached today's upload limit. Try again tomorrow, or ask a Planwise admin."
    ),
    "ai_limit": ErrorSpec(
        429, "The limit for Meetings and AI is used up. Ask a Planwise admin to raise it."
    ),
    "internal_error": ErrorSpec(
        500,
        "Something went wrong on our side. Try again; if it keeps happening, "
        "tell your Planwise admin and quote the reference.",
    ),
    "provider_error": ErrorSpec(
        502, "The outside service Planwise uses for this returned an error. Try again."
    ),
    "service_unavailable": ErrorSpec(
        503, "Planwise is having trouble right now. Try again in a minute."
    ),
    "disk_full": ErrorSpec(
        507, "The server is running out of space, so uploads are paused. Tell your Planwise admin."
    ),
}

_STATUS_TO_CODE = {
    404: "not_found",
    405: "method_not_allowed",
    413: "payload_too_large",
    500: "internal_error",
    503: "service_unavailable",
}


class AppError(Exception):
    def __init__(
        self,
        code: str,
        *,
        message: str | None = None,
        details: dict[str, Any] | None = None,
        headers: dict[str, str] | None = None,
    ) -> None:
        spec = CATALOGUE[code]
        super().__init__(code)
        self.code = code
        self.status = spec.status
        self.message = message or spec.message
        self.details = details or {}
        self.headers = headers


def error_body(code: str, message: str, details: dict[str, Any] | None = None) -> dict[str, Any]:
    return {
        "error": {
            "code": code,
            "message": message,
            "details": details or {},
            "request_id": request_id_var.get(),
        }
    }


def error_response(
    code: str,
    *,
    status: int | None = None,
    message: str | None = None,
    details: dict[str, Any] | None = None,
    headers: dict[str, str] | None = None,
) -> JSONResponse:
    spec = CATALOGUE[code]
    return JSONResponse(
        error_body(code, message or spec.message, details),
        status_code=status or spec.status,
        headers=headers,
    )


async def _app_error(_: Request, exc: Exception) -> JSONResponse:
    assert isinstance(exc, AppError)
    return error_response(exc.code, message=exc.message, details=exc.details, headers=exc.headers)


async def _http_error(_: Request, exc: Exception) -> JSONResponse:
    assert isinstance(exc, StarletteHTTPException)
    code = _STATUS_TO_CODE.get(exc.status_code, "bad_request")
    message = "We can't find that page or item." if code == "not_found" else None
    return error_response(code, status=exc.status_code, message=message, headers=exc.headers)


async def _validation_error(_: Request, exc: Exception) -> JSONResponse:
    assert isinstance(exc, RequestValidationError)
    fields = [
        {"field": ".".join(str(p) for p in err.get("loc", ())[1:]), "problem": err.get("msg", "")}
        for err in exc.errors()
    ]
    return error_response("validation_failed", details={"fields": fields})


def install_error_handlers(app: FastAPI) -> None:
    app.add_exception_handler(AppError, _app_error)
    app.add_exception_handler(StarletteHTTPException, _http_error)
    app.add_exception_handler(RequestValidationError, _validation_error)
