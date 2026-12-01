"""Import every model here so Alembic sees the full metadata."""

from app.models.base import Base
from app.models.job_run import JobRun

__all__ = ["Base", "JobRun"]
