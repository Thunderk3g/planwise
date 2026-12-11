#!/usr/bin/env bash
# Load test: 30 people for 60 seconds, optionally while a backup runs (architecture.md 14).
# The stack must run with PLANWISE_DOMAIN=planwise.test and PLANWISE_ENV=development; the script
# creates one account per simulated person. Usage: scripts/load-test.sh [--with-backup]
set -euo pipefail
cd "$(dirname "$0")/.."
export MSYS_NO_PATHCONV=1

caddy_ip="${PLANWISE_CADDY_IP:-172.28.84.10}"
repo="$( (pwd -W 2>/dev/null || pwd) )"
docker compose exec -T api dotnet Planwise.Api.dll cli seed-load "${LOAD_USERS:-30}" >/dev/null
docker compose exec -T valkey sh -c "valkey-cli --scan --pattern 'login:*' | xargs -r valkey-cli del" >/dev/null

backup_pid=""
if [[ "${1:-}" == "--with-backup" ]]; then
  docker compose exec -T backup planwise-backup run >/tmp/planwise-load-backup.log 2>&1 &
  backup_pid=$!
fi

status=0
docker run --rm --network planwise_default --add-host "planwise.test:$caddy_ip" \
  -e LOAD_USERS="${LOAD_USERS:-30}" -e LOAD_SECONDS="${LOAD_SECONDS:-60}" \
  -v "$repo/scripts:/scripts:ro" \
  python:3.12.16-slim-trixie@sha256:5b5fe805d367f8f5a359ded6ab2652b7f9a206453ee6ee789c0045ba6ec15016 \
  python /scripts/load_test.py || status=$?

if [[ -n "$backup_pid" ]]; then
  if wait "$backup_pid"; then
    echo "Backup during the load test: OK"
  else
    echo "Backup during the load test FAILED (see /tmp/planwise-load-backup.log)"
    status=1
  fi
fi
scripts/check-memory.sh 2200 || status=1
exit "$status"
