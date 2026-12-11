#!/usr/bin/env bash
# DEVELOPMENT ONLY: create an age key pair in ./dev-backup.agekey and put its public key
# into BACKUP_AGE_RECIPIENTS in the settings file, so local backups can run.
# Production keys are created by each key holder on their own computer (README, "Backups").
set -euo pipefail
cd "$(dirname "$0")/.."

settings=".env"
keyfile="dev-backup.agekey"
[[ -e "$settings" ]] || { echo "Run scripts/init-env.sh first." >&2; exit 1; }
prefix="$(sed -n 's/^PLANWISE_IMAGE_PREFIX=//p' "$settings" | tail -1)"
image="${prefix:-ghcr.io/thunderk3g/planwise}-backup:dev"
if [[ ! -e "$keyfile" ]]; then
  docker run --rm --entrypoint age-keygen "$image" 2>/dev/null >"$keyfile"
  chmod 600 "$keyfile"
fi
public_key="$(grep -o 'age1[0-9a-z]*' "$keyfile" | head -1)"
[[ -n "$public_key" ]] || { echo "Could not read the public key from $keyfile" >&2; exit 1; }

tmp="$(mktemp)"
sed "s|^BACKUP_AGE_RECIPIENTS=.*|BACKUP_AGE_RECIPIENTS=$public_key|" "$settings" >"$tmp"
cat "$tmp" >"$settings"
rm -f "$tmp"
echo "Development backup key: $keyfile (public key $public_key)"
