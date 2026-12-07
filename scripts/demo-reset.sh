#!/usr/bin/env bash
# Reset the demo: wipe the database and uploaded files, rebuild, migrate and seed.
# Development stack only (PLANWISE_ENV=development from compose.dev.yml).
#
#   scripts/demo-reset.sh --yes
#
# Everything in the demo is dated relative to the day it is seeded, so run this on the
# morning of the demo. It removes the Postgres and attachments volumes and nothing else:
# the Caddy certificate volume and the backups volume are kept.
# Sign in afterwards as demo-admin@example.com with the password "demo password 1".
set -euo pipefail
cd "$(dirname "$0")/.."
export MSYS_NO_PATHCONV=1
export COMPOSE_FILE="docker-compose.yml${COMPOSE_PATH_SEPARATOR:-:}compose.dev.yml"
case "$(uname -s)" in
  MINGW* | MSYS* | CYGWIN*)
    export COMPOSE_FILE="docker-compose.yml;compose.dev.yml"
    # Windows usually keeps port 80 for itself. The demo only needs HTTPS, so plain HTTP
    # moves to 8088 unless the settings file or the shell already chose a port.
    if [ -z "${PLANWISE_HTTP_PORT:-}" ] && ! grep -q '^PLANWISE_HTTP_PORT=' .env 2>/dev/null; then
      export PLANWISE_HTTP_PORT=8088
    fi
    ;;
esac

if [ "${1:-}" != "--yes" ]; then
  echo "This deletes every project, task and uploaded file in the local Planwise stack." >&2
  echo "Run it again as: scripts/demo-reset.sh --yes" >&2
  exit 2
fi

project="$(docker compose config --format json | sed -n 's/^ *"name": "\(.*\)",\{0,1\}$/\1/p' | head -1)"
project="${project:-planwise}"

echo "Stopping the stack..."
docker compose down --remove-orphans
for volume in pgdata attachments meetings; do
  if docker volume rm "${project}_${volume}" >/dev/null 2>&1; then
    echo "Removed ${project}_${volume}"
  fi
done

echo "Building and starting..."
docker compose up -d --build --wait postgres valkey
docker compose up -d --build migrate api worker web caddy
tries=0
until docker compose exec -T api python -c "import urllib.request; urllib.request.urlopen('http://127.0.0.1:8000/api/v1/health', timeout=3)" >/dev/null 2>&1; do
  tries=$((tries + 1))
  if [ "$tries" -gt 90 ]; then
    echo "The API did not become healthy. See: docker compose logs migrate api" >&2
    exit 1
  fi
  sleep 2
done

echo "Seeding the demo..."
docker compose exec -T api python -m app.cli seed-demo
echo "Done. Open https://${PLANWISE_DOMAIN:-localhost}/ and sign in as demo-admin@example.com / demo password 1"
