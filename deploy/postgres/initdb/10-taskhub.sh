#!/usr/bin/env bash
# Runs once, when the postgres container initialises an empty data volume.
set -euo pipefail
: "${TASKHUB_OWNER_PASSWORD:?TASKHUB_OWNER_PASSWORD must be set}"
: "${TASKHUB_APP_PASSWORD:?TASKHUB_APP_PASSWORD must be set}"
: "${TASKHUB_BACKUP_PASSWORD:?TASKHUB_BACKUP_PASSWORD must be set}"

psql -v ON_ERROR_STOP=1 --username "$POSTGRES_USER" --dbname "$POSTGRES_DB" \
  -v owner_pw="$TASKHUB_OWNER_PASSWORD" \
  -v app_pw="$TASKHUB_APP_PASSWORD" \
  -v backup_pw="$TASKHUB_BACKUP_PASSWORD" \
  -f /taskhub-sql/roles.sql
psql -v ON_ERROR_STOP=1 --username "$POSTGRES_USER" --dbname "$POSTGRES_DB" -f /taskhub-sql/database.sql
