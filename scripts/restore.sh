#!/usr/bin/env bash
# Restore Planwise from a backup (architecture.md 9.4).
#
# Usage:
#   scripts/restore.sh --release backup-20261201-0200 --identity /path/to/key.txt
#   scripts/restore.sh --local backup-20261201-0200   --identity /path/to/key.txt
#   scripts/restore.sh --local safety-20261201-101500 --identity /path/to/key.txt
# Add --yes to skip the confirmation question.
#
# The key file is a key holder's age private key. It is read only by the restore container.
set -euo pipefail
cd "$(dirname "$0")/.."
# Git Bash on Windows would otherwise rewrite container paths such as /backups/... .
export MSYS_NO_PATHCONV=1

source_kind="" name="" identity="" assume_yes=0
while (($#)); do
  case "$1" in
    --release) source_kind=release; name="${2:?}"; shift 2 ;;
    --local) source_kind=local; name="${2:?}"; shift 2 ;;
    --identity) identity="${2:?}"; shift 2 ;;
    --yes) assume_yes=1; shift ;;
    *) echo "Unknown option: $1" >&2; exit 2 ;;
  esac
done
[[ -n "$source_kind" && -n "$identity" ]] || { sed -n '3,10p' "$0"; exit 2; }
[[ -r "$identity" ]] || { echo "Cannot read key file: $identity" >&2; exit 1; }
# `pwd -W` gives a C:/... path under Git Bash, which Docker Desktop can mount.
identity_abs="$(cd "$(dirname "$identity")" && (pwd -W 2>/dev/null || pwd))/$(basename "$identity")"

case "$source_kind" in
  release) dir="/backups/restore/$name" ;;
  local)
    case "$name" in
      safety-*) dir="/backups/safety/$name" ;;
      *) dir="/backups/daily/$name" ;;
    esac ;;
esac

if ((!assume_yes)); then
  echo "This REPLACES the Planwise database and attachments with backup $name."
  echo "Everyone will be signed out. Changes made after that backup are lost."
  read -r -p "Type RESTORE to continue: " answer
  [[ "$answer" == "RESTORE" ]] || { echo "Cancelled."; exit 1; }
fi

restore_run() { docker compose --profile restore run --rm "$@"; }
key_mount=(-v "$identity_abs:/keys/identity:ro")

echo "1/6 Stopping Planwise (the database keeps running)"
docker compose stop caddy web api worker backup

if [[ "$source_kind" == release ]]; then
  echo "2/6 Downloading $name from GitHub"
  restore_run restore fetch "$name"
else
  echo "2/6 Using the local copy $dir"
fi

echo "3/6 Restoring the database"
restore_run "${key_mount[@]}" restore restore-db "$dir" /keys/identity

echo "4/6 Bringing the database up to this version's schema"
if ! docker compose run --rm migrate; then
  echo "Migrations failed. If the backup is from a newer Planwise version, deploy that version"
  echo "first (scripts/upgrade.sh VERSION), then run this restore again."
  exit 1
fi

echo "5/6 Signing everyone out and restoring files"
restore_run restore post-restore
restore_run --user 0 "${key_mount[@]}" restore restore-files "$dir" /keys/identity

echo "6/6 Starting Planwise"
docker compose up -d --wait
echo "Restore of $name finished."
