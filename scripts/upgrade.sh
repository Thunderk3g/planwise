#!/usr/bin/env bash
# Upgrade (or roll back) Planwise to a released version (architecture.md 9.3).
# Usage: scripts/upgrade.sh VERSION
#
# 1. preflight (including a backup under 26 hours old)
# 2. pull the new images
# 3. stop the worker and take a verified safety dump
# 4. run migrations; if they fail, the previous release keeps running
# 5. start the new release and wait until it is healthy
# Rolling back = running this script with the previous version (migrations are additive).
set -euo pipefail
cd "$(dirname "$0")/.."
# Git Bash on Windows would otherwise rewrite container paths such as /backups/... .
export MSYS_NO_PATHCONV=1

version="${1:?usage: scripts/upgrade.sh VERSION}"
settings=".env"
history="upgrade-history.log"

current_version() { sed -n 's/^PLANWISE_VERSION=//p' "$settings" | tail -1; }
set_version() {
  local tmp; tmp="$(mktemp)"
  sed "s/^PLANWISE_VERSION=.*/PLANWISE_VERSION=$1/" "$settings" >"$tmp"
  cat "$tmp" >"$settings"; rm -f "$tmp"
}

scripts/init-env.sh --add-missing
scripts/preflight.sh --upgrade

previous="$(current_version)"
echo "Upgrading Planwise from $previous to $version"
set_version "$version"

restore_previous() {
  echo "Keeping the previous release ($previous) running."
  set_version "$previous"
  docker compose up -d worker
}

if ! docker compose pull --quiet; then
  echo "Could not pull images for $version."
  set_version "$previous"
  exit 1
fi

docker compose stop worker
if ! docker compose run --rm backup safety-dump; then
  echo "The safety dump failed, so the upgrade stopped before changing anything."
  restore_previous
  exit 1
fi

if ! docker compose run --rm migrate; then
  echo "Migrations failed. Nothing was changed by the failed migration (it runs in one transaction)."
  restore_previous
  exit 1
fi

docker compose up -d --wait
echo "$(date -u +%Y-%m-%dT%H:%M:%SZ) upgraded $previous -> $version" >>"$history"

# Keep images for the current and previous versions only.
prefix="$(sed -n 's/^PLANWISE_IMAGE_PREFIX=//p' "$settings" | tail -1)"
if [[ -n "$prefix" ]]; then
  docker image ls --format '{{.Repository}}:{{.Tag}}' |
    grep -E "^${prefix}-(api|web|caddy|backup):" |
    grep -vE ":(${version}|${previous})$" |
    xargs -r docker image rm >/dev/null 2>&1 || true
fi
echo "Planwise $version is running."
