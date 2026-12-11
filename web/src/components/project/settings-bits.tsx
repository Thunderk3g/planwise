"use client";

/** Small parts the project settings sections share: a bordered list, its skeleton, the role picker. */
import type { ReactNode } from "react";

import { useHeldChoice } from "@/components/commit-inputs";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import { Skeleton } from "@/components/ui/skeleton";
import type { Role } from "@/lib/types";
import { cn } from "@/lib/utils";

/** The rows of a settings section (statuses, labels, members): one frame, a line between rows. */
export function SettingsList({ children, className, ...props }: { children: ReactNode; className?: string; "aria-label"?: string }) {
  return (
    <ul className={cn("flex min-w-0 flex-col divide-y rounded-md border", className)} {...props}>
      {children}
    </ul>
  );
}

/** A settings list while it loads. */
export function SettingsListSkeleton({ rows = 3, label = "Loading" }: { rows?: number; label?: string }) {
  return (
    <div role="status" aria-busy="true" className="flex flex-col divide-y rounded-md border">
      <span className="sr-only">{label}</span>
      {Array.from({ length: rows }, (_, i) => (
        <div key={i} className="flex items-center gap-3 px-3 py-3">
          <Skeleton className={cn("h-4", i % 2 ? "w-2/5" : "w-1/3")} />
          <Skeleton className="ml-auto h-4 w-20" />
        </div>
      ))}
    </div>
  );
}

/** What a person may do in the project. Three choices, so a Select that opens over the page. */
export function RoleSelect({
  value,
  onValueChange,
  roles,
  disabled,
  size,
  className,
  ...trigger
}: {
  value: Role;
  onValueChange: (role: Role) => void;
  roles: { value: Role; label: string }[];
  disabled?: boolean;
  size?: "sm" | "default";
  className?: string;
  id?: string;
  "aria-label"?: string;
  "aria-describedby"?: string;
  "aria-invalid"?: boolean;
}) {
  // A role typed on the closed button (type-ahead) is reported once, where the person stops.
  const held = useHeldChoice(value, (next) => onValueChange(next as Role));
  return (
    <Select {...held.select} disabled={disabled}>
      <SelectTrigger size={size} className={className} {...trigger} {...held.trigger}>
        <SelectValue />
      </SelectTrigger>
      <SelectContent>
        {roles.map((role) => (
          <SelectItem key={role.value} value={role.value}>
            {role.label}
          </SelectItem>
        ))}
      </SelectContent>
    </Select>
  );
}
