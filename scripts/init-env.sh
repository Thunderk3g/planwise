#!/usr/bin/env bash
# Create the settings file (.env) from .env.example, replacing every __GENERATE__
# with a random secret. Refuses to overwrite an existing settings file.
set -euo pipefail
cd "$(dirname "$0")/.."

target=".env"
if [[ -e "$target" ]]; then
  echo "$target already exists; not overwriting it." >&2
  exit 1
fi

random_secret() { od -An -tx1 -N24 /dev/urandom | tr -d ' \n'; }

umask 077
while IFS= read -r line || [[ -n "$line" ]]; do
  if [[ "$line" == *"=__GENERATE__" ]]; then
    printf '%s=%s\n' "${line%%=*}" "$(random_secret)"
  else
    printf '%s\n' "$line"
  fi
done < .env.example > "$target"
echo "Created $target with generated passwords. Review TASKHUB_DOMAIN, CADDY_TLS and the backup settings."
