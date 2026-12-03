#!/usr/bin/env bash
# Runs once, when the postgres container initialises an empty data volume.
set -euo pipefail
: "${PLANWISE_OWNER_PASSWORD:?PLANWISE_OWNER_PASSWORD must be set}"
: "${PLANWISE_APP_PASSWORD:?PLANWISE_APP_PASSWORD must be set}"
: "${PLANWISE_BACKUP_PASSWORD:?PLANWISE_BACKUP_PASSWORD must be set}"

psql -v ON_ERROR_STOP=1 --username "$POSTGRES_USER" --dbname "$POSTGRES_DB" \
  -v owner_pw="$PLANWISE_OWNER_PASSWORD" \
  -v app_pw="$PLANWISE_APP_PASSWORD" \
  -v backup_pw="$PLANWISE_BACKUP_PASSWORD" \
  -f /planwise-sql/roles.sql
psql -v ON_ERROR_STOP=1 --username "$POSTGRES_USER" --dbname "$POSTGRES_DB" -f /planwise-sql/database.sql
