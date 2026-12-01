"""Public health check: 200 or 503 only, no details (M8)."""

from __future__ import annotations

from fastapi import APIRouter, Depends
from sqlalchemy.exc import SQLAlchemyError

from app.core.errors import AppError
from app.db import Database, get_database

router = APIRouter()


@router.get("/health", include_in_schema=False)
def health(db: Database = Depends(get_database)) -> dict[str, str]:  # noqa: B008
    try:
        db.ping()
    except SQLAlchemyError as exc:
        raise AppError("service_unavailable") from exc
    return {"status": "ok"}
