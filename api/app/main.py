"""FastAPI application factory. Run with: uvicorn --factory app.main:create_app"""

from __future__ import annotations

from collections.abc import AsyncIterator
from contextlib import asynccontextmanager

from fastapi import FastAPI

from app.config import Settings, get_settings
from app.core.errors import install_error_handlers
from app.core.middleware import BodyLimitMiddleware, RequestIdMiddleware, SecurityHeadersMiddleware
from app.db import Database
from app.logging import configure_logging
from app.routers import health

API_PREFIX = "/api/v1"


def create_app(settings: Settings | None = None) -> FastAPI:
    settings = settings or get_settings()
    configure_logging(settings.log_level)
    show_docs = settings.taskhub_env == "development"

    @asynccontextmanager
    async def lifespan(app: FastAPI) -> AsyncIterator[None]:
        yield
        app.state.db.dispose()

    app = FastAPI(
        title="TaskHub API",
        version=settings.taskhub_version,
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

    install_error_handlers(app)
    app.include_router(health.router, prefix=API_PREFIX)

    # Last added runs first: request ID → body limit → security headers → routes.
    app.add_middleware(SecurityHeadersMiddleware)
    app.add_middleware(
        BodyLimitMiddleware,
        default_limit=settings.body_limit_bytes,
        upload_limit=settings.upload_body_limit_bytes,
    )
    app.add_middleware(RequestIdMiddleware)
    return app
