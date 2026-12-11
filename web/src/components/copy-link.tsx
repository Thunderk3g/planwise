"use client";

import { useRef, useState } from "react";

import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";

/**
 * Copies the text of `input`. The Clipboard API exists only on HTTPS (and localhost), so on
 * plain HTTP (CADDY_TLS=off) this falls back to selecting the field and the older copy
 * command, which browsers still allow there during a click.
 */
async function copyFrom(input: HTMLInputElement): Promise<boolean> {
  if (window.isSecureContext && navigator.clipboard) {
    try {
      await navigator.clipboard.writeText(input.value);
      return true;
    } catch {
      // Fall through to the older method (for example, permission refused).
    }
  }
  input.focus();
  input.select();
  input.setSelectionRange(0, input.value.length);
  try {
    // Deprecated but still the only way to copy outside a secure context.
    return document.execCommand("copy");
  } catch {
    return false;
  }
}

/** A one-time link an admin passes on (chat, email) when Planwise can't email it. */
export function CopyLink({ link, label }: { link: string; label: string }) {
  const input = useRef<HTMLInputElement>(null);
  const [state, setState] = useState<"idle" | "copied" | "failed">("idle");
  return (
    <div className="flex flex-col gap-2">
      <p className="text-sm">{label}</p>
      <div className="flex gap-2">
        <Input ref={input} readOnly value={link} onFocus={(e) => e.target.select()} aria-label="Link" className="font-mono text-xs" />
        <Button
          variant="outline"
          onClick={async () => {
            if (!input.current) return;
            setState((await copyFrom(input.current)) ? "copied" : "failed");
          }}
        >
          {state === "copied" ? "Copied" : "Copy"}
        </Button>
      </div>
      {state === "failed" ? (
        <p role="status" className="text-sm text-muted-foreground">
          Couldn&apos;t copy automatically. The link is selected: press Ctrl+C (⌘C on a Mac) to copy it.
        </p>
      ) : null}
    </div>
  );
}
