#!/usr/bin/env bash
# Record the feature tour: demo-video/record.sh [PROJECT_KEY]
# Needs the local demo stack running and seeded (scripts/demo-reset.sh --yes).
# Writes demo-video/taskhub-feature-tour.webm, and .mp4 when ffmpeg is installed.
# The tour creates one project (key CPL by default), so reset the demo afterwards.
set -euo pipefail
cd "$(dirname "$0")/.."
export MSYS_NO_PATHCONV=1
repo="$( (pwd -W 2>/dev/null || pwd) )"
image="mcr.microsoft.com/playwright:v1.65.1-noble"

rm -rf demo-video/raw
# Sharing Caddy's network makes https://localhost inside the container the demo site.
docker run --rm --ipc=host --network container:taskhub-caddy-1 \
  -e NODE_PATH=/e2e/node_modules -e TOUR_KEY="${1:-CPL}" -e DEMO_PASSWORD="${DEMO_PASSWORD:-demo password 1}" \
  -v "$repo/e2e:/e2e:ro" -v "$repo/demo-video:/out" -w /out \
  "$image" node /out/feature-tour.cjs

raw="$(ls demo-video/raw/*.webm | head -1)"
mv "$raw" demo-video/taskhub-feature-tour.webm
rm -rf demo-video/raw
if command -v ffmpeg >/dev/null 2>&1; then
  ffmpeg -y -loglevel error -i demo-video/taskhub-feature-tour.webm \
    -c:v libx264 -preset slow -crf 20 -pix_fmt yuv420p -movflags +faststart -an \
    demo-video/taskhub-feature-tour.mp4
fi
ls -la demo-video/taskhub-feature-tour.*
