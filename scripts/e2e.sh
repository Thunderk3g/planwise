#!/usr/bin/env bash
# Run the Playwright end-to-end tests against the running stack, from a container on the
# stack's network. The stack must be started with PLANWISE_DOMAIN=planwise.test.
# Usage: scripts/e2e.sh [playwright test arguments]
set -euo pipefail
cd "$(dirname "$0")/.."
export MSYS_NO_PATHCONV=1

image="mcr.microsoft.com/playwright:v1.65.1-noble@sha256:1507cbfc550a63a6b7396791ca4f00df17beb56342d2447b3f106c306f525579"
caddy_ip="$(sed -n 's/^PLANWISE_CADDY_IP=//p' .env 2>/dev/null | tail -1)"
caddy_ip="${PLANWISE_CADDY_IP:-${caddy_ip:-172.28.84.10}}"
repo="$( (pwd -W 2>/dev/null || pwd) )"

# Fixed people and an E2E project (refused unless the api runs with PLANWISE_ENV=development).
docker compose exec -T api dotnet Planwise.Api.dll cli seed-e2e
# The tests try a wrong password on purpose; repeated runs must not lock the test accounts.
docker compose exec -T valkey sh -c "valkey-cli --scan --pattern 'login:*' | xargs -r valkey-cli del" >/dev/null

docker run --rm --ipc=host \
  --network planwise_default \
  --add-host "planwise.test:$caddy_ip" \
  -e CI="${CI:-}" -e npm_config_update_notifier=false -e BASE_URL=https://planwise.test \
  -v "$repo/e2e:/e2e" -w /e2e \
  "$image" \
  sh -c 'npm ci --no-audit --no-fund --loglevel=error && npx playwright test "$@"' playwright "$@"
