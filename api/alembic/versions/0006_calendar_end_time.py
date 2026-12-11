"""Calendar events: an optional end time, as in a shared calendar.

Revision ID: 0006
Revises: 0005
Create Date: 2026-12-08

Additive only: one nullable column and its check.
"""

from collections.abc import Sequence

import sqlalchemy as sa

from alembic import op

revision: str = "0006"
down_revision: str | None = "0005"
branch_labels: str | Sequence[str] | None = None
depends_on: str | Sequence[str] | None = None


def upgrade() -> None:
    op.add_column("calendar_events", sa.Column("end_time", sa.Time(), nullable=True))
    op.create_check_constraint(
        op.f("ck_calendar_events_end_time"),
        "calendar_events",
        "end_time IS NULL OR end_time > at_time",
    )


def downgrade() -> None:
    raise NotImplementedError("Planwise rolls forward only (architecture.md 9.3)")
