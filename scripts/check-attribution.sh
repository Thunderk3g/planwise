#!/bin/bash
# Fails if the "Built by Wisp-tech" credit has been taken out of Planwise (see NOTICE).
# Run from the repository root; CI runs it on every push.
set -euo pipefail

LOGO_SHA256="02040e2bc8cdcb074782d8b06275bf467111ffec092791103d9380c0fd04f15f"
missing=0

need() { # file, text that must be in it
  if ! grep -qF -- "$2" "$1" 2>/dev/null; then
    echo "missing: '$2' in $1" >&2
    missing=1
  fi
}

need NOTICE "Designed and built by Wisp-tech."
need web/src/components/brand.tsx 'Built by <strong className="font-semibold">Wisp-tech</strong>'
need web/src/components/brand.tsx 'src="/brand/wisp-tech-logo.png"'
need "web/src/app/(auth)/layout.tsx" "<BuiltBy light"
need "web/src/app/(auth)/layout.tsx" '<BuiltBy className="lg:hidden" />'
need web/src/components/app-shell.tsx '<BuiltBy className="mt-auto'
need web/src/components/app-shell.tsx '<BuiltBy className="px-2.5 pb-1 pt-3" />'
need web/src/components/app-shell.tsx "Planwise · Built by Wisp-tech"
need web/src/app/layout.tsx 'creator: "Wisp-tech"'
need web/src/proxy.ts "brand/"
need api/src/Planwise.Api/Http/Middleware.cs 'headers["X-Built-By"] = "Wisp-tech"'
need api/src/Planwise.Api/Core/Mail.cs "Sent by Planwise, built by Wisp-tech."
need deploy/caddy/common.caddy 'X-Built-By "Wisp-tech"'
need deploy/caddy/srv/errors/restarting.html "Planwise is built by Wisp-tech."

if ! echo "$LOGO_SHA256  web/public/brand/wisp-tech-logo.png" | sha256sum -c --status - 2>/dev/null; then
  echo "missing or changed: web/public/brand/wisp-tech-logo.png" >&2
  missing=1
fi

if [ "$missing" -ne 0 ]; then
  echo "The Wisp-tech credit is required in Planwise (see NOTICE)." >&2
  exit 1
fi
echo "Wisp-tech credit present."
