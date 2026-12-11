#!/usr/bin/env bash
# Record the feature tour: demo-video/record.sh [PROJECT_KEY]
# Needs the local demo stack running and seeded (scripts/demo-reset.sh --yes).
# Writes demo-video/planwise-feature-tour.webm, and .mp4 when ffmpeg is installed.
# The tour creates one project (key CPL by default), so reset the demo afterwards.
#
# English voice-over: set SARVAM_API_KEY (and have node and ffmpeg installed). The lines in
# demo-video/narration.json are spoken by Sarvam text-to-speech before the recording, each
# caption then stays up for as long as its line, and the result is
# demo-video/planwise-feature-tour-English.mp4 with a matching .srt. Audio already in
# demo-video/tts is reused, so the key is only needed for new or changed lines.
# TOUR_TAIL is the pause in seconds after each spoken line (default 0.45); the twelve-minute
# cut was recorded with TOUR_TAIL=1.2.
set -euo pipefail
cd "$(dirname "$0")/.."
export MSYS_NO_PATHCONV=1
repo="$( (pwd -W 2>/dev/null || pwd) )"
image="mcr.microsoft.com/playwright:v1.65.1-noble"

if [ -n "${SARVAM_API_KEY:-}" ]; then
  node demo-video/tts.cjs
fi

rm -rf demo-video/raw
# Sharing Caddy's network makes https://localhost inside the container the demo site.
docker run --rm --ipc=host --network container:planwise-caddy-1 \
  -e NODE_PATH=/e2e/node_modules -e TOUR_KEY="${1:-CPL}" -e TOUR_TAIL="${TOUR_TAIL:-0.45}" -e DEMO_PASSWORD="${DEMO_PASSWORD:-demo password 1}" \
  -v "$repo/e2e:/e2e:ro" -v "$repo/demo-video:/out" -w /out \
  "$image" node /out/feature-tour.cjs

raw="$(ls demo-video/raw/*.webm | head -1)"
mv "$raw" demo-video/planwise-feature-tour.webm
mv demo-video/raw/marks.json demo-video/planwise-feature-tour.marks.json
rm -rf demo-video/raw
if command -v ffmpeg >/dev/null 2>&1; then
  # The last frame is held for a moment so the closing line does not end on a cut.
  ffmpeg -y -loglevel error -i demo-video/planwise-feature-tour.webm \
    -vf tpad=stop_mode=clone:stop_duration=1.5 -c:v libx264 -preset slow -crf 20 -pix_fmt yuv420p -movflags +faststart -an \
    demo-video/planwise-feature-tour.mp4
  if [ -f demo-video/tts/durations.json ]; then
    node demo-video/narrate.cjs
  fi
fi
ls -la demo-video/planwise-feature-tour*
