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

from app.logging import request_id_var


@dataclass(frozen=True)
class ErrorSpec:
    status: int
    message: str


CATALOGUE: dict[str, ErrorSpec] = {
    "bad_request": ErrorSpec(400, "TaskHub couldn't understand that request."),
    "not_found": ErrorSpec(404, "We can't find that page or item."),
    "method_not_allowed": ErrorSpec(405, "That action isn't available here."),
    "payload_too_large": ErrorSpec(
        413, "That is too large. Files can be up to 25 MB; other requests up to 1 MB."
    ),
    "validation_failed": ErrorSpec(
        422, "Some of the information isn't valid. Check the highlighted fields and try again."
    ),
    "internal_error": ErrorSpec(
        500,
        "Something went wrong on our side. Try again; if it keeps happening, "
        "tell your TaskHub admin and quote the reference.",
    ),
    "service_unavailable": ErrorSpec(
        503, "TaskHub is having trouble right now. Try again in a minute."
    ),
}

_STATUS_TO_CODE = {spec.status: code for code, spec in CATALOGUE.items()}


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
    return error_response(code, status=exc.status_code, headers=exc.headers)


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
