"""FastAPI application factory. Run with: uvicorn --factory app.main:create_app"""

from __future__ import annotations

from collections.abc import AsyncIterator
from contextlib import asynccontextmanager

from fastapi import FastAPI

from app.config import Settings, get_settings
from app.core.errors import install_error_handlers
from app.core.middleware import (
    BodyLimitMiddleware,
    LicenceMiddleware,
    RequestIdMiddleware,
    SecurityHeadersMiddleware,
)
from app.core.ratelimit import RateLimiter
from app.core.security import use_fast_hashing
from app.core.session import SessionMiddleware
from app.db import Database
from app.logging import configure_logging
from app.routers import ROUTERS

API_PREFIX = "/api/v1"


def create_app(settings: Settings | None = None) -> FastAPI:
    settings = settings or get_settings()
    configure_logging(settings.log_level)
    use_fast_hashing(settings.fast_password_hashing and settings.planwise_env == "test")
    show_docs = settings.planwise_env == "development"

    @asynccontextmanager
    async def lifespan(app: FastAPI) -> AsyncIterator[None]:
        yield
        app.state.db.dispose()
        app.state.limiter.close()

    app = FastAPI(
        title="Planwise API",
        version=settings.planwise_version,
        docs_url=f"{API_PREFIX}/docs" if show_docs else None,
        redoc_url=None,
        openapi_url=f"{API_PREFIX}/openapi.json" if show_docs else None,
        lifespan=lifespan,
        # No telemetry (requirements.md): turn off FastAPI's built-in OpenTelemetry hooks.
        telemetry={
            "tracing": False,
            "metrics": False,
            "logs": False,
            "operation_spans": False,
            "auto_configure": False,
        },
    )
    app.state.settings = settings
    app.state.db = Database(settings)
    app.state.limiter = RateLimiter(settings.valkey_url)

    install_error_handlers(app)
    for router in ROUTERS:
        app.include_router(router, prefix=API_PREFIX)

    # Last added runs first:
    # request ID -> security headers -> body limit -> session/CSRF -> licence -> routes.
    app.add_middleware(LicenceMiddleware, tz=settings.tz, prefix=API_PREFIX)
    app.add_middleware(
        SessionMiddleware, settings=settings, db=app.state.db, limiter=app.state.limiter
    )
    app.add_middleware(
        BodyLimitMiddleware,
        default_limit=settings.body_limit_bytes,
        upload_limit=settings.upload_body_limit_bytes,
    )
    app.add_middleware(SecurityHeadersMiddleware)
    app.add_middleware(RequestIdMiddleware)
    return app
