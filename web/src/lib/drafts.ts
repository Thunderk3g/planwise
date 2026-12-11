"use client";

/**
 * Drafts in browser storage, keyed by person and item (architecture.md 4.2, G2). They survive
 * an idle sign-out, a reload and an upgrade, and are cleared on an explicit sign-out.
 */
import { useCallback, useEffect, useRef, useState } from "react";

const PREFIX = "planwise:draft:";
/** The prefix before the product was renamed; drafts written then are still read. */
const OLD_PREFIX = "taskhub:draft:";
/** When storage is full, drafts not touched for this long make room for the one being typed. */
const OLD_AFTER_MS = 30 * 24 * 60 * 60 * 1000;

function storage(): Storage | null {
  try {
    return window.localStorage;
  } catch {
    return null;
  }
}

export function loadDraft<T>(userId: string, key: string): T | null {
  const store = storage();
  const raw = store?.getItem(`${PREFIX}${userId}:${key}`) ?? store?.getItem(`${OLD_PREFIX}${userId}:${key}`);
  if (!raw) return null;
  try {
    return JSON.parse(raw) as T;
  } catch {
    return null;
  }
}

export function saveDraft<T>(userId: string, key: string, value: T | null) {
  const store = storage();
  if (!store) return;
  const name = `${PREFIX}${userId}:${key}`;
  if (value === null) {
    store.removeItem(name);
    store.removeItem(`${OLD_PREFIX}${userId}:${key}`);
    return;
  }
  const text = JSON.stringify({ value, saved: Date.now() });
  try {
    store.setItem(name, text);
  } catch {
    // Storage is full. Typing must go on, so make room once and otherwise go without a draft.
    try {
      dropOldDrafts(store, name);
      store.setItem(name, text);
    } catch {
      // Still full: the text stays on the screen, it is only not kept across a reload.
    }
  }
}

function dropOldDrafts(store: Storage, keep: string) {
  const before = Date.now() - OLD_AFTER_MS;
  for (const name of Object.keys(store)) {
    if (name === keep || !(name.startsWith(PREFIX) || name.startsWith(OLD_PREFIX))) continue;
    let saved = 0;
    try {
      saved = Number((JSON.parse(store.getItem(name) ?? "{}") as { saved?: number }).saved) || 0;
    } catch {
      // Not readable: it is of no use to anyone.
    }
    if (saved < before) store.removeItem(name);
  }
}

export function clearDrafts(userId: string) {
  const store = storage();
  if (!store) return;
  const prefixes = [`${PREFIX}${userId}:`, `${OLD_PREFIX}${userId}:`];
  for (const name of Object.keys(store)) if (prefixes.some((prefix) => name.startsWith(prefix))) store.removeItem(name);
}

/**
 * State that is mirrored to a draft. `restored` is true when a saved draft was found on load.
 * Call `clear()` after a successful save.
 */
export function useDraft<T>(userId: string, key: string, initial: T) {
  const [value, setValue] = useState<T>(initial);
  const [restored, setRestored] = useState(false);
  const loaded = useRef<string | null>(null);

  useEffect(() => {
    if (loaded.current === key) return;
    loaded.current = key;
    const saved = loadDraft<{ value: T }>(userId, key);
    if (saved) {
      // Restoring from browser storage after mount (storage is not available on the server).
      // eslint-disable-next-line react-hooks/set-state-in-effect
      setValue(saved.value);
      setRestored(true);
    }
  }, [key, userId]);

  const update = useCallback(
    (next: T) => {
      setValue(next);
      saveDraft(userId, key, next);
    },
    [key, userId],
  );

  const clear = useCallback(() => {
    saveDraft(userId, key, null);
    setRestored(false);
  }, [key, userId]);

  return { value, setValue: update, restored, clear, reset: setValue };
}
