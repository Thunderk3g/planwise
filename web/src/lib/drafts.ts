"use client";

/**
 * Drafts in browser storage, keyed by person and item (architecture.md 4.2, G2). They survive
 * an idle sign-out, a reload and an upgrade, and are cleared on an explicit sign-out.
 */
import { useCallback, useEffect, useRef, useState } from "react";

const PREFIX = "planwise:draft:";

function storage(): Storage | null {
  try {
    return window.localStorage;
  } catch {
    return null;
  }
}

export function loadDraft<T>(userId: string, key: string): T | null {
  const raw = storage()?.getItem(`${PREFIX}${userId}:${key}`);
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
  if (value === null) store.removeItem(name);
  else store.setItem(name, JSON.stringify({ value, saved: Date.now() }));
}

export function clearDrafts(userId: string) {
  const store = storage();
  if (!store) return;
  const prefix = `${PREFIX}${userId}:`;
  for (const name of Object.keys(store)) if (name.startsWith(prefix)) store.removeItem(name);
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
