"use client";

import { useHeldChoice } from "@/components/commit-inputs";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import type { Prefs } from "@/lib/types";

export type EmailMode = { value: Prefs["email_mode"]; label: string };

/**
 * "Email me": how often Planwise sends email. It saves the moment it changes, so letters typed
 * on the closed button are held until the person stops (see useHeldChoice): passing "Never"
 * on the way to another choice must not switch the emails off.
 */
export function EmailModeSelect({
  value,
  modes,
  onChoose,
  disabled,
  ...trigger
}: {
  value: Prefs["email_mode"];
  modes: EmailMode[];
  onChoose: (mode: Prefs["email_mode"]) => void;
  disabled?: boolean;
  id?: string;
  "aria-describedby"?: string;
  "aria-invalid"?: boolean;
}) {
  const held = useHeldChoice(value, (next) => onChoose(next as Prefs["email_mode"]));
  return (
    <Select {...held.select} disabled={disabled}>
      <SelectTrigger {...trigger} {...held.trigger}>
        <SelectValue />
      </SelectTrigger>
      <SelectContent>
        {modes.map((mode) => (
          <SelectItem key={mode.value} value={mode.value}>
            {mode.label}
          </SelectItem>
        ))}
      </SelectContent>
    </Select>
  );
}
