"use client";

/**
 * Inputs for fields that SAVE when they change (an item's due date, its status), as opposed
 * to fields of a form that is saved with a button.
 *
 * The browser's own events are too eager for that:
 * - a date input fires `change` every time the typed parts happen to form a valid date, so
 *   typing one date with the keyboard saved four or five different dates, and sometimes an
 *   empty one last;
 * - a closed native select fires `change` for every arrow key, so going from the first
 *   status to the fourth with the keyboard passed through (and saved) the second and third.
 *
 * Both components keep what is being typed or browsed to themselves and report one value,
 * when the person is done: on blur, on Enter, or at once for a pick with the mouse.
 */
import { useEffect, useRef, useState, type ComponentProps } from "react";

import { Input, Select } from "@/components/ui/input";

/** How long a value reached with the keyboard is held before it is saved without a blur. */
const SETTLE_MS = 1200;

export function SavedDateInput({
  value,
  onSave,
  ...rest
}: Omit<ComponentProps<typeof Input>, "value" | "onChange" | "type"> & {
  /** The saved date, YYYY-MM-DD, or null. */
  value: string | null;
  onSave: (value: string | null) => void;
}) {
  // What is being typed; null when nothing is: the field then shows the saved date, so a
  // save that failed is not left on screen as if it had worked.
  const [typed, setTyped] = useState<string | null>(null);
  const typing = useRef(false);

  const commit = (next: string) => {
    typing.current = false;
    setTyped(null);
    if ((next || null) !== value) onSave(next || null);
  };

  return (
    <Input
      {...rest}
      type="date"
      value={typed ?? value ?? ""}
      onKeyDown={(event) => {
        rest.onKeyDown?.(event);
        if (event.key === "Enter") {
          if (typed !== null) commit(typed);
        } else if (event.key === "Escape") {
          typing.current = false;
          setTyped(null);
        } else if (event.key.length === 1 || event.key.startsWith("Arrow") || event.key === "Backspace" || event.key === "Delete") {
          typing.current = true;
        }
      }}
      onChange={(event) => {
        // A day picked from the calendar pop-up arrives without typing: save it at once.
        if (typing.current) setTyped(event.target.value);
        else commit(event.target.value);
      }}
      onBlur={(event) => {
        rest.onBlur?.(event);
        if (typed === null) return;
        // Half a date (a part still empty) reads as "" but is not a request to clear it.
        if (event.target.validity.badInput) {
          typing.current = false;
          setTyped(null);
        } else {
          commit(typed);
        }
      }}
    />
  );
}

export function ChoiceSelect({
  value,
  onChoose,
  children,
  ...rest
}: Omit<ComponentProps<typeof Select>, "value" | "onChange"> & {
  value: string;
  onChoose: (value: string) => void;
}) {
  // The option reached with the keyboard and not yet reported.
  const [held, setHeld] = useState<string | null>(null);
  const browsing = useRef(false);
  const timer = useRef<number | undefined>(undefined);
  useEffect(() => () => window.clearTimeout(timer.current), []);

  const choose = (next: string) => {
    window.clearTimeout(timer.current);
    browsing.current = false;
    setHeld(null);
    if (next !== value) onChoose(next);
  };

  return (
    <Select
      {...rest}
      value={held ?? value}
      onPointerDown={(event) => {
        rest.onPointerDown?.(event);
        browsing.current = false;
      }}
      onKeyDown={(event) => {
        rest.onKeyDown?.(event);
        if (event.key === "Enter") {
          browsing.current = false;
          if (held !== null) choose(held);
        } else if (event.key === "Escape") {
          window.clearTimeout(timer.current);
          browsing.current = false;
          setHeld(null);
        } else if (event.key.length === 1 || event.key.startsWith("Arrow") || ["Home", "End", "PageUp", "PageDown"].includes(event.key)) {
          browsing.current = event.key !== " ";
        }
      }}
      onChange={(event) => {
        const next = event.target.value;
        if (!browsing.current) return choose(next);
        // Passing an option on the way to another one: wait until the person stops.
        setHeld(next);
        window.clearTimeout(timer.current);
        timer.current = window.setTimeout(() => choose(next), SETTLE_MS);
      }}
      onBlur={(event) => {
        rest.onBlur?.(event);
        if (held !== null) choose(held);
      }}
    >
      {children}
    </Select>
  );
}
