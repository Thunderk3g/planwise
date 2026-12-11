#!/usr/bin/env bash
# Typecheck and lint the web app inside the build image's dependency layer, so no local
# node_modules is needed: scripts/web-check.sh
set -euo pipefail
cd "$(dirname "$0")/.."
root="$(pwd -W 2>/dev/null || pwd)"
docker build -q --target deps -t planwise-web-deps web >/dev/null
MSYS_NO_PATHCONV=1 docker run --rm \
  -v "$root/web/src:/app/src:ro" \
  -v "$root/web/public:/app/public:ro" \
  -v "$root/web/tsconfig.json:/app/tsconfig.json:ro" \
  -v "$root/web/eslint.config.mjs:/app/eslint.config.mjs:ro" \
  -v "$root/web/next.config.ts:/app/next.config.ts:ro" \
  -v "$root/web/next-env.d.ts:/app/next-env.d.ts:ro" \
  planwise-web-deps sh -c "npx tsc --noEmit && npx eslint src && echo 'web check: ok'"
