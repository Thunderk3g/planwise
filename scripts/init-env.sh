#!/usr/bin/env bash
# Create the settings file (.env) from .env.example, replacing every __GENERATE__
# with a random secret. Refuses to overwrite an existing settings file.
#
#   scripts/init-env.sh                 create .env
#   scripts/init-env.sh --add-missing   add settings that are new in .env.example to an
#                                       existing .env (after an upgrade); nothing is changed
set -euo pipefail
cd "$(dirname "$0")/.."

target=".env"
random_secret() { od -An -tx1 -N24 /dev/urandom | tr -d ' \n'; }
render() { # line -> line with a generated secret if needed
  local line="$1"
  if [[ "$line" == *"=__GENERATE__" ]]; then
    printf '%s=%s\n' "${line%%=*}" "$(random_secret)"
  else
    printf '%s\n' "$line"
  fi
}

umask 077
if [[ "${1:-}" == "--add-missing" ]]; then
  [[ -e "$target" ]] || { echo "$target does not exist; run scripts/init-env.sh first." >&2; exit 1; }
  added=()
  while IFS= read -r line || [[ -n "$line" ]]; do
    [[ "$line" =~ ^([A-Z][A-Z0-9_]*)= ]] || continue
    key="${BASH_REMATCH[1]}"
    if ! grep -q "^${key}=" "$target"; then
      [[ -n "$(tail -c1 "$target")" ]] && printf '\n' >>"$target"
      render "$line" >>"$target"
      added+=("$key")
    fi
  done < .env.example
  if ((${#added[@]})); then
    echo "Added to $target: ${added[*]}"
  else
    echo "$target already has every setting."
  fi
  exit 0
fi

if [[ -e "$target" ]]; then
  echo "$target already exists; not overwriting it. (Use --add-missing after an upgrade.)" >&2
  exit 1
fi
while IFS= read -r line || [[ -n "$line" ]]; do
  render "$line"
done < .env.example > "$target"
echo "Created $target with generated passwords. Review PLANWISE_DOMAIN, CADDY_TLS and the backup settings."
