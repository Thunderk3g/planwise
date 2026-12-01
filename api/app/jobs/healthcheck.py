"""Docker healthcheck for the worker: healthy if a tick finished in the last 5 minutes."""

from __future__ import annotations

import sys
import time
from pathlib import Path

MAX_AGE_SECONDS = 300


def is_healthy(path: str, max_age: float = MAX_AGE_SECONDS, now: float | None = None) -> bool:
    try:
        modified = Path(path).stat().st_mtime
    except FileNotFoundError:
        return False
    return ((now or time.time()) - modified) <= max_age


def main() -> int:  # pragma: no cover - thin CLI wrapper
    from app.config import get_settings

    return 0 if is_healthy(get_settings().worker_heartbeat_file) else 1


if __name__ == "__main__":  # pragma: no cover
    sys.exit(main())
