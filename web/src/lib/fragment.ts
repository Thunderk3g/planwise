"use client";

import { useSyncExternalStore } from "react";

/** The token travels in the URL fragment, so it never reaches server logs (architecture.md 4.2). */
export function useFragmentToken(): string | null {
  return useSyncExternalStore(
    (notify) => {
      window.addEventListener("hashchange", notify);
      return () => window.removeEventListener("hashchange", notify);
    },
    () => new URLSearchParams(window.location.hash.slice(1)).get("token"),
    () => null,
  );
}

/** Only same-site paths, so a crafted link can't send people elsewhere after signing in. */
export function safeNext(value: string | null): string {
  if (!value || !value.startsWith("/") || value.startsWith("//") || value.startsWith("/\\")) return "/";
  // Browsers drop tabs and line breaks from URLs, which would turn "/\t/host" into "//host".
  if ([...value].some((ch) => ch < " " || ch === "\u007f")) return "/";
  try {
    const resolved = new URL(value, window.location.origin);
    if (resolved.origin !== window.location.origin) return "/";
    return resolved.pathname + resolved.search + resolved.hash;
  } catch {
    return "/";
  }
}
