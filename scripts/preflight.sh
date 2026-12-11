#!/usr/bin/env bash
# Check that this machine can run Planwise (architecture.md 9.3, M26).
# Usage: scripts/preflight.sh [--upgrade]
#   --upgrade  also require the Planwise stack to be running with a backup under 26 hours old
set -euo pipefail
cd "$(dirname "$0")/.."
# Git Bash on Windows would otherwise rewrite container paths such as /backups/... .
export MSYS_NO_PATHCONV=1

settings=".env"
problems=0
warnings=0
ok()   { printf '  ok    %s\n' "$*"; }
warn() { printf '  WARN  %s\n' "$*"; warnings=$((warnings + 1)); }
bad()  { printf '  FAIL  %s\n' "$*"; problems=$((problems + 1)); }
version_at_least() { [[ "$(printf '%s\n%s\n' "$2" "$1" | sort -V | head -1)" == "$2" ]]; }

echo "Planwise preflight"

docker_version="$(docker version --format '{{.Server.Version}}' 2>/dev/null || true)"
if [[ -z "$docker_version" ]]; then bad "Docker is not running or not installed"
elif version_at_least "$docker_version" 20.10.10; then ok "Docker $docker_version"
else bad "Docker $docker_version is too old (need 20.10.10 or newer)"; fi

compose_version="$(docker compose version --short 2>/dev/null | sed 's/^v//' || true)"
if [[ -z "$compose_version" ]]; then bad "Docker Compose v2 is not installed"
elif version_at_least "$compose_version" 2.7.0; then ok "Docker Compose $compose_version"
else bad "Docker Compose $compose_version is too old (need 2.7.0 or newer)"; fi

arch="$(docker info --format '{{.Architecture}}' 2>/dev/null || uname -m)"
case "$arch" in
  x86_64|amd64) ok "CPU architecture $arch" ;;
  *) bad "CPU architecture $arch: Planwise images are built for amd64 only" ;;
esac

mem_bytes="$(docker info --format '{{.MemTotal}}' 2>/dev/null || echo 0)"
if ((mem_bytes >= 3500 * 1024 * 1024)); then ok "Memory $((mem_bytes / 1024 / 1024)) MB"
else warn "Memory $((mem_bytes / 1024 / 1024)) MB: 4 GB is the supported minimum"; fi

if [[ -r /proc/meminfo ]]; then
  swap_kb="$(awk '/^SwapTotal/ {print $2}' /proc/meminfo)"
  if ((swap_kb >= 1024 * 1024)); then ok "Swap $((swap_kb / 1024)) MB"
  else warn "Less than 1 GB swap: create a 2 GB swap file (README, Install)"; fi
fi

free_kb="$(df -Pk . | awk 'NR==2 {print $4}')"
if ((free_kb >= 5 * 1024 * 1024)); then ok "Free disk $((free_kb / 1024 / 1024)) GB"
else bad "Only $((free_kb / 1024)) MB free disk: need at least 5 GB"; fi

if [[ ! -f "$settings" ]]; then
  bad "Settings file missing: run scripts/init-env.sh"
else
  if grep -q '__GENERATE__' "$settings"; then bad "Settings file still has __GENERATE__ values: run scripts/init-env.sh again on a fresh copy"
  else ok "Settings file present"; fi
  if grep -q '^BACKUP_AGE_RECIPIENTS=$' "$settings"; then warn "BACKUP_AGE_RECIPIENTS is empty: backups will not run"; fi
  if grep -q '^BACKUP_GITHUB_REPO=$' "$settings"; then warn "No off-site backups: BACKUP_GITHUB_REPO is empty"; fi
fi

if [[ "${1:-}" == "--upgrade" ]]; then
  if docker compose exec -T backup planwise-backup healthcheck >/dev/null 2>&1; then
    ok "Last backup is under 26 hours old"
  else
    bad "No successful backup in the last 26 hours (or the stack is not running): fix backups before upgrading"
  fi
fi

echo
if ((problems)); then
  echo "Preflight failed: $problems problem(s), $warnings warning(s)."
  exit 1
fi
echo "Preflight passed with $warnings warning(s)."
