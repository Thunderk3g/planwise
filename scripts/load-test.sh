#!/usr/bin/env bash
# Load test: 30 people for 60 seconds, optionally while a backup runs (architecture.md 14).
# The stack must run with TASKHUB_DOMAIN=taskhub.test and the e2e accounts (scripts/e2e.sh
# creates them). Usage: scripts/load-test.sh [--with-backup]
set -euo pipefail
cd "$(dirname "$0")/.."
export MSYS_NO_PATHCONV=1

caddy_ip="${TASKHUB_CADDY_IP:-172.28.84.10}"
repo="$( (pwd -W 2>/dev/null || pwd) )"
docker compose exec -T api python -m app.cli seed-e2e >/dev/null
docker compose exec -T valkey sh -c "valkey-cli --scan --pattern 'login:*' | xargs -r valkey-cli del" >/dev/null

backup_pid=""
if [[ "${1:-}" == "--with-backup" ]]; then
  docker compose exec -T backup taskhub-backup run >/tmp/taskhub-load-backup.log 2>&1 &
  backup_pid=$!
fi

status=0
docker run --rm --network taskhub_default --add-host "taskhub.test:$caddy_ip" \
  -e LOAD_USERS="${LOAD_USERS:-30}" -e LOAD_SECONDS="${LOAD_SECONDS:-60}" \
  -v "$repo/scripts:/scripts:ro" python:3.12-slim python /scripts/load_test.py || status=$?

if [[ -n "$backup_pid" ]]; then
  wait "$backup_pid" && echo "Backup during the load test: OK" || { echo "Backup during the load test FAILED"; status=1; }
fi
scripts/check-memory.sh 2200 || status=1
exit "$status"
