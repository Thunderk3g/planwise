"""One-shot migration entry point: `python -m app.migrate`.

1. Refuse to run if the OS collation library changed since the database was created (B2),
   because text indexes may then be silently wrong.
2. `alembic upgrade head`, in one transaction, as planwise_owner.
"""

from __future__ import annotations

import logging
import sys
from pathlib import Path

from alembic.config import Config
from sqlalchemy import Connection, create_engine, text
from sqlalchemy.engine import URL
from sqlalchemy.pool import NullPool

from alembic import command
from app.config import get_settings
from app.logging import configure_logging

logger = logging.getLogger("planwise.migrate")

ALEMBIC_INI = Path(__file__).resolve().parent.parent / "alembic.ini"


class CollationMismatchError(RuntimeError):
    pass


def check_collation(conn: Connection) -> None:
    row = conn.execute(
        text(
            "SELECT datcollversion, pg_database_collation_actual_version(oid) "
            "FROM pg_database WHERE datname = current_database()"
        )
    ).one()
    recorded, actual = row
    if recorded is not None and actual is not None and recorded != actual:
        raise CollationMismatchError(
            f"The database collation version changed from {recorded} to {actual} "
            "(the Postgres image's OS library was updated). Text indexes may be wrong. "
            "Follow 'Collation version changed' in docs/ops.md: REINDEX DATABASE, then "
            "ALTER DATABASE ... REFRESH COLLATION VERSION, then run migrate again."
        )


def alembic_config(url: URL) -> Config:
    config = Config(str(ALEMBIC_INI))
    config.set_main_option("script_location", str(ALEMBIC_INI.parent / "alembic"))
    config.attributes["url"] = url
    return config


def migrate(url: URL) -> None:
    engine = create_engine(url, poolclass=NullPool)
    try:
        with engine.connect() as conn:
            check_collation(conn)
    finally:
        engine.dispose()
    command.upgrade(alembic_config(url), "head")


def main() -> int:  # pragma: no cover - process entry point, exercised by the compose stack
    settings = get_settings()
    configure_logging(settings.log_level)
    try:
        migrate(settings.owner_database_url)
    except CollationMismatchError as exc:
        logger.error(str(exc))
        return 2
    except Exception:
        logger.exception("migration failed; the previous release keeps running")
        return 1
    logger.info("migrations up to date")
    return 0


if __name__ == "__main__":  # pragma: no cover
    sys.exit(main())
