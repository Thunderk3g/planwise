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
  return value;
}
