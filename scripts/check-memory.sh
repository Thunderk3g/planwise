#!/usr/bin/env bash
# Fail if the Planwise containers together use more than LIMIT_MB of memory (architecture.md 3.2).
# Usage: scripts/check-memory.sh LIMIT_MB
set -euo pipefail
limit_mb="${1:?usage: scripts/check-memory.sh LIMIT_MB}"
docker stats --no-stream --format '{{.Name}} {{.MemUsage}}' | grep '^planwise-' | tee /dev/stderr |
  awk -v limit="$limit_mb" '
    function mb(v) {
      if (v ~ /GiB$/) return v * 1024; if (v ~ /MiB$/) return v + 0;
      if (v ~ /KiB$/) return v / 1024; if (v ~ /B$/) return v / 1048576; return v + 0
    }
    { total += mb($2) }
    END {
      printf "Total: %.0f MB (limit %d MB)\n", total, limit
      exit (total > limit)
    }'
