import * as React from "react"

// Planwise: the side menu becomes a sheet below Tailwind's `lg` (1024px), the width the
// shell has always switched at. components/ui/sidebar.tsx uses `lg:` classes to match.
const MOBILE_BREAKPOINT = 1024
const QUERY = `(max-width: ${MOBILE_BREAKPOINT - 1}px)`

function subscribe(onChange: () => void) {
  const mql = window.matchMedia(QUERY)
  mql.addEventListener("change", onChange)
  return () => mql.removeEventListener("change", onChange)
}

/** True below the `lg` breakpoint. False while rendering on the server. */
export function useIsMobile() {
  return React.useSyncExternalStore(
    subscribe,
    () => window.matchMedia(QUERY).matches,
    () => false
  )
}
