# syntax=docker/dockerfile:1
# Planwise API image: also runs the worker (python -m app.jobs.worker) and migrations (python -m app.migrate).
ARG PYTHON_IMAGE=python:3.12.16-slim-trixie@sha256:5b5fe805d367f8f5a359ded6ab2652b7f9a206453ee6ee789c0045ba6ec15016

FROM ${PYTHON_IMAGE} AS base
ENV PYTHONDONTWRITEBYTECODE=1 \
    PYTHONUNBUFFERED=1 \
    UV_LINK_MODE=copy \
    UV_PYTHON_DOWNLOADS=never \
    UV_PROJECT_ENVIRONMENT=/app/.venv
WORKDIR /app

FROM base AS build
RUN pip install --no-cache-dir uv==0.13.10
COPY pyproject.toml uv.lock ./
RUN uv sync --frozen --no-dev --no-install-project
COPY alembic.ini ./
COPY alembic ./alembic
COPY app ./app

# Test image: same code plus dev dependencies (used by CI and `docker compose run api-test`).
FROM build AS test
RUN uv sync --frozen
COPY tests ./tests
ENV PATH=/app/.venv/bin:$PATH
CMD ["pytest"]

FROM base AS runtime
# A new volume takes its owner from the folder it is mounted on, so uploads and meeting
# recordings work on a fresh install.
RUN groupadd --gid 10001 planwise \
 && useradd --uid 10001 --gid planwise --no-create-home --shell /usr/sbin/nologin planwise \
 && mkdir -p /data/attachments /data/meetings \
 && chown 10001:10001 /data/attachments /data/meetings
COPY --from=build /app /app
ENV PATH=/app/.venv/bin:$PATH
ARG PLANWISE_VERSION=dev
ENV PLANWISE_VERSION=${PLANWISE_VERSION}
USER 10001:10001
EXPOSE 8000
# API_WORKERS: how many API processes (default 2, the size for a 2 vCPU server). Each has its
# own database pool (DB_POOL_SIZE + DB_MAX_OVERFLOW, default 5 + 2). `python -m app.migrate`
# refuses to run when workers x (pool + overflow) + 7 (worker 3, migrations 2, backup 2) is
# more than Postgres max_connections less its 3 superuser connections (docs/scaling.md).
# `exec` keeps uvicorn as PID 1 so it gets the stop signal.
ENV API_WORKERS=2
CMD ["sh", "-c", "exec uvicorn --factory app.main:create_app --host 0.0.0.0 --port 8000 --workers \"${API_WORKERS:-2}\" --proxy-headers --no-access-log --timeout-graceful-shutdown 20"]
