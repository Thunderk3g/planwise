#!/usr/bin/env bash
# Tests for lib/retention.jq. Run: bash deploy/backup/tests/test_retention.sh  (needs jq)
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
jqprog="$here/../lib/retention.jq"
fail=0

check() { # name, input-json, expected-json
  local got
  got="$(jq -c -f "$jqprog" <<<"$2" | jq -c 'sort')"
  if [[ "$got" == "$(jq -c 'sort' <<<"$3")" ]]; then
    echo "ok   $1"
  else
    echo "FAIL $1: got $got expected $3"; fail=1
  fi
}

# 30 nightly verified backups, one per day in November 2026; attachment chain restarts on the 1st.
releases="$(jq -nc '[range(1;31) as $d
  | {tag: ("backup-202611" + ($d|tostring|if length==1 then "0"+. else . end)),
     created: ("2026-11-" + ($d|tostring|if length==1 then "0"+. else . end) + "T20:15:00Z"),
     manifest: {kind: "nightly", verified: true,
                attachments: {chain: [range(1;$d+1) | "backup-202611" + (tostring|if length==1 then "0"+. else . end)]}}}]')"

# All of November is one chain, so the kept backups need every release in it.
check "chain keeps its base and members" "$releases" '[]'

# Same, but the chain restarts every 8 days: only chains of kept backups survive.
chained="$(jq -c 'map(.manifest.attachments.chain = (
  (.tag[-2:]|tonumber) as $d | (((($d-1)/8)|floor)*8+1) as $base
  | [range($base;$d+1) | "backup-202611" + (tostring|if length==1 then "0"+. else . end)]))' <<<"$releases")"
# Kept: daily 24..30; newest per ISO week for the last 4 weeks: 30 (W49), 29 (W48), 22 (W47),
# 15 (W46). Their chains are 25..30, 17..24, 17..22 and 9..15, so 1..8 and 16 go.
check "kept backups keep their chain" "$chained" "$(jq -nc '[range(1;9) | "backup-2026110\(.)"] + ["backup-20261116"]')"

# Without chains: only daily + weekly survive.
plain="$(jq -c 'map(.manifest.attachments.chain = [])' <<<"$releases")"
# Kept: 24..30 plus 22 and 15; everything else older than the newest goes.
check "plain retention" "$plain" "$(jq -nc '[range(1;31) | select(. < 24 and . != 22 and . != 15)
  | "backup-202611" + (tostring|if length==1 then "0"+. else . end)]')"

# A newer failed (unverified) release is never deleted; older unverified ones are.
with_failed="$(jq -c '. + [{tag:"backup-20261201", created:"2026-12-01T20:15:00Z", manifest:{kind:"nightly", verified:false}},
                         {tag:"backup-20261115b", created:"2026-11-15T21:00:00Z", manifest:{kind:"nightly", verified:false}}]
                     | map(.manifest.attachments.chain //= [])' <<<"$plain")"
got="$(jq -c -f "$jqprog" <<<"$with_failed")"
if jq -e 'index("backup-20261201") == null and index("backup-20261115b") != null' <<<"$got" >/dev/null; then
  echo "ok   unverified releases"
else
  echo "FAIL unverified releases: $got"; fail=1
fi

check "nothing verified: delete nothing" '[{"tag":"backup-x","created":"2026-11-01T00:00:00Z","manifest":{"kind":"nightly","verified":false}}]' '[]'
exit $fail
