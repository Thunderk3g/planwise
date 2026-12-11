"use client";

/**
 * The row of filters above a list (web/UI.md, "Filters"): each filter is a Select that says
 * what it filters, switches sit at the end, and "Clear filters" appears as soon as anything
 * is narrowed, so there is always one obvious way back to the full list.
 */
import { XIcon } from "lucide-react";
import type { ReactNode } from "react";

import { Button } from "@/components/ui/button";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import { cn } from "@/lib/utils";

export function FilterBar({
  label = "Filters",
  children,
  active = false,
  onClear,
  className,
}: {
  /** Names the group for screen readers: "Filter projects". */
  label?: string;
  children: ReactNode;
  /** True when any filter narrows the list; shows "Clear filters". */
  active?: boolean;
  onClear?: () => void;
  className?: string;
}) {
  return (
    <div role="group" aria-label={label} data-slot="filter-bar" className={cn("mb-4 flex flex-wrap items-center gap-x-3 gap-y-2", className)}>
      {children}
      {active && onClear ? (
        <Button variant="ghost" size="sm" onClick={onClear}>
          <XIcon aria-hidden />
          Clear filters
        </Button>
      ) : null}
    </div>
  );
}

// Radix Select does not allow an item with an empty value, so "everything" gets a stand-in.
const ALL = "__all__";

export type FilterOption = { value: string; label: string };

/**
 * One filter: a Select whose button reads "Group: Marketing". `value` is null for "all".
 * For a long list (more than about 15 options, or people and projects) use NativeSelect
 * instead: the phone's own picker is easier to scroll and search.
 */
export function FilterSelect({
  label,
  value,
  onValueChange,
  options,
  allLabel = "All",
  className,
}: {
  label: string;
  value: string | null;
  onValueChange: (value: string | null) => void;
  options: FilterOption[];
  /** The text of the "no filter" choice: "All groups". */
  allLabel?: string;
  className?: string;
}) {
  return (
    <Select value={value ?? ALL} onValueChange={(next) => onValueChange(next === ALL ? null : next)}>
      <SelectTrigger size="sm" aria-label={label} className={cn("w-auto max-w-full min-w-36", value !== null && "border-primary", className)}>
        <span className="flex min-w-0 items-center gap-1.5">
          <span className="text-muted-foreground">{label}:</span>
          <SelectValue />
        </span>
      </SelectTrigger>
      <SelectContent>
        <SelectItem value={ALL}>{allLabel}</SelectItem>
        {options.map((option) => (
          <SelectItem key={option.value} value={option.value}>
            {option.label}
          </SelectItem>
        ))}
      </SelectContent>
    </Select>
  );
}
