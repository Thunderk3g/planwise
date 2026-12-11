"use client";

/**
 * One clock for everything on screen that counts time down or up ("2 h left", "Overdue by
 * 5 min"). Text worked out once, when it was drawn, goes stale between two refreshes of its
 * data: a "5 min left" badge stayed there after its time had passed.
 *
 * It is one timer for the whole tab, however many badges read it, and it makes no request.
 */
import { useSyncExternalStore } from "react";

const TICK_MS = 60_000;
let now = Date.now();
let timer: number | undefined;
const listeners = new Set<() => void>();

function tick() {
  now = Date.now();
  for (const listener of listeners) listener();
}

function subscribe(listener: () => void) {
  listeners.add(listener);
  if (timer === undefined) {
    now = Date.now();
    timer = window.setInterval(tick, TICK_MS);
    // A tab that was in the background (or a laptop that slept) catches up when it is shown.
    document.addEventListener("visibilitychange", tick);
  }
  return () => {
    listeners.delete(listener);
    if (listeners.size === 0) {
      window.clearInterval(timer);
      timer = undefined;
      document.removeEventListener("visibilitychange", tick);
    }
  };
}

/** The time now in milliseconds, new every minute. */
export function useMinuteClock(): number {
  return useSyncExternalStore(
    subscribe,
    () => now,
    () => now,
  );
}
