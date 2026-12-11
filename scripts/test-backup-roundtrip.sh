#!/usr/bin/env bash
# Backup and restore round trip against the running development stack (CI and local):
# add a marker row, take a nightly backup, delete the row, restore, and check it is back.
# Needs a development backup key (scripts/dev-backup-key.sh).
set -euo pipefail
cd "$(dirname "$0")/.."
export MSYS_NO_PATHCONV=1

sql() { docker compose exec -T postgres psql -U postgres -d planwise -At -c "$1" | tr -d '\r'; }

sql "DELETE FROM job_runs WHERE job = 'roundtrip-marker'" >/dev/null
sql "INSERT INTO job_runs (job, period_key, status) VALUES ('roundtrip-marker', 'x', 'ok')" >/dev/null
docker compose run --rm backup run
tag="$(docker compose exec -T backup sh -c 'ls -1 /backups/daily | tail -1' | tr -d '\r')"
# jq runs inside the backup image, so the host needs nothing beyond Docker and bash.
manifest_field() { docker compose exec -T backup jq -r "$1" "/backups/daily/$tag/manifest.json" | tr -d '\r'; }

server_major="$(manifest_field '.postgres | split(".")[0]')"
dump_major="$(manifest_field '.pg_dump | capture("(?<v>[0-9]+)[.]").v')"
[[ "$server_major" == "$dump_major" ]] || { echo "pg_dump $dump_major does not match server $server_major"; exit 1; }
[[ "$(manifest_field .verified)" == true ]] || { echo "backup not verified"; exit 1; }

sql "DELETE FROM job_runs WHERE job = 'roundtrip-marker'" >/dev/null
bash scripts/restore.sh --local "$tag" --identity dev-backup.agekey --yes
[[ "$(sql "SELECT count(*) FROM job_runs WHERE job = 'roundtrip-marker'")" == 1 ]] || { echo "marker row not restored"; exit 1; }
sql "DELETE FROM job_runs WHERE job = 'roundtrip-marker'" >/dev/null
echo "Backup round trip passed ($tag, pg_dump $dump_major = server $server_major)."
