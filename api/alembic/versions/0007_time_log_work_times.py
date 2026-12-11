"""Time entries: when on the day the work was done (an optional start and end time).

Revision ID: 0007
Revises: 0006
Create Date: 2026-12-08

Additive only: two nullable columns and their check. Entries logged before keep no times.
"""

from collections.abc import Sequence

import sqlalchemy as sa

from alembic import op

revision: str = "0007"
down_revision: str | None = "0006"
branch_labels: str | Sequence[str] | None = None
depends_on: str | Sequence[str] | None = None


def upgrade() -> None:
    op.add_column("time_logs", sa.Column("start_time", sa.Time(), nullable=True))
    op.add_column("time_logs", sa.Column("end_time", sa.Time(), nullable=True))
    op.create_check_constraint(
        op.f("ck_time_logs_work_times"),
        "time_logs",
        "end_time IS NULL OR (start_time IS NOT NULL AND end_time > start_time)",
    )


def downgrade() -> None:
    raise NotImplementedError("Planwise rolls forward only (architecture.md 9.3)")
