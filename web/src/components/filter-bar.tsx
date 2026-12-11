"use client";

/**
 * The row of filters above a list (web/UI.md, "Filters"). Every filter is one box that says
 * what it filters ("Group: Marketing", "Assignee: Anyone", "Due from: 12/01/2027"), switches
 * sit at the end, and "Clear filters" appears as soon as anything is narrowed, so there is
 * always one obvious way back to the full list.
 *
 * - FilterBar: the row. `collapsible` folds it behind one "Filters" button on a phone.
 * - FilterSelect: a short, fixed list (a Radix Select); options can carry a dot or an icon.
 * - FilterNativeSelect: a long list, or people, projects, clients (the browser's <select>).
 * - FilterDate: a date. It reports a date once, when it is whole, not once per typed part.
 */
import { ChevronDownIcon, SlidersHorizontalIcon, XIcon } from "lucide-react";
import { useId, useState, type ReactNode } from "react";

import { SavedDateInput } from "@/components/commit-inputs";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { NativeSelect } from "@/components/ui/native-select";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import { cn } from "@/lib/utils";

export function FilterBar({
  label = "Filters",
  children,
  active = false,
  onClear,
  collapsible = false,
  count,
  className,
}: {
  /** Names the group for screen readers: "Filter projects". */
  label?: string;
  children: ReactNode;
  /** True when any filter narrows the list; shows "Clear filters". */
  active?: boolean;
  onClear?: () => void;
  /**
   * For a bar with more than two or three filters: on a phone they are shown only when asked
   * for, behind a "Filters" button, and stacked one per line. Stacked and always open, they
   * would push the list off the screen.
   */
  collapsible?: boolean;
  /** With `collapsible`: how many filters are narrowing the list, shown on the button. */
  count?: number;
  className?: string;
}) {
  const [open, setOpen] = useState(false);
  const id = useId();
  const bar = (
    <div
      id={collapsible ? id : undefined}
      role="group"
      aria-label={label}
      data-slot="filter-bar"
      className={cn(
        "mb-4 flex flex-wrap items-center gap-x-3 gap-y-2",
        collapsible && "mb-0 max-sm:grid max-sm:grid-cols-1 max-sm:items-stretch max-sm:[&_[data-slot=select-trigger]]:w-full",
        collapsible && !open && "max-sm:hidden",
        className,
      )}
    >
      {children}
      {active && onClear ? (
        <Button variant="ghost" size="sm" className="max-sm:justify-self-start" onClick={onClear}>
          <XIcon aria-hidden />
          Clear filters
        </Button>
      ) : null}
    </div>
  );
  if (!collapsible) return bar;
  // The bar's own bottom margin moves to the wrapper, unless the caller took it off (`mb-0`).
  const flush = /(^|\s)mb-0(\s|$)/.test(className ?? "");
  return (
    <div data-slot="filter-bar-fold" className={cn("flex min-w-0 flex-col gap-2", !flush && "mb-4")}>
      <Button variant="outline" size="sm" className="self-start sm:hidden" aria-expanded={open} aria-controls={id} onClick={() => setOpen((value) => !value)}>
        <SlidersHorizontalIcon aria-hidden />
        Filters
        {count ? <Badge variant="default">{count}</Badge> : null}
        <ChevronDownIcon aria-hidden className={cn("text-muted-foreground transition-transform", open && "rotate-180")} />
      </Button>
      {bar}
    </div>
  );
}

// Radix Select does not allow an item with an empty value, so "everything" gets a stand-in.
const ALL = "__all__";

export type FilterOption = { value: string; label: string; /** A dot or a decorative icon before the words. */ icon?: ReactNode };

/**
 * One filter over a short, fixed list: a Select whose button reads "Group: Marketing".
 * `value` is null for "all". For a long list (more than about 15 options, or people and
 * projects) use FilterNativeSelect: the phone's own picker is easier to scroll and search.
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
      <SelectTrigger size="sm" aria-label={label} className={cn("h-9 w-auto max-w-full min-w-36 md:h-8", value !== null && "border-primary", className)}>
        <span className="flex min-w-0 items-center gap-1.5 [&>[data-slot=select-value]]:flex [&>[data-slot=select-value]]:min-w-0 [&>[data-slot=select-value]]:items-center [&>[data-slot=select-value]]:gap-1.5">
          <span className="text-muted-foreground">{label}:</span>
          <SelectValue />
        </span>
      </SelectTrigger>
      <SelectContent>
        <SelectItem value={ALL}>{allLabel}</SelectItem>
        {options.map((option) => (
          <SelectItem key={option.value} value={option.value}>
            {option.icon}
            {option.label}
          </SelectItem>
        ))}
      </SelectContent>
    </Select>
  );
}

/** The box a filter with a native control sits in: it reads "Assignee: Anyone", like the Select filters beside it. */
function FilterBox({ label, htmlFor, active, children, className }: { label: string; htmlFor: string; active: boolean; children: ReactNode; className?: string }) {
  return (
    <div
      data-slot="filter-box"
      className={cn(
        "flex h-9 max-w-full min-w-0 items-center rounded-md border border-input bg-transparent shadow-xs transition-[color,box-shadow] focus-within:border-ring focus-within:ring-[3px] focus-within:ring-ring/50 md:h-8 dark:bg-input/30",
        active && "border-primary",
        className,
      )}
    >
      {/* The colon is drawn, not written: the control is named "Due from", not "Due from:". */}
      <label htmlFor={htmlFor} className="shrink-0 pl-3 text-base whitespace-nowrap text-muted-foreground after:content-[':'] md:text-sm">
        {label}
      </label>
      {children}
    </div>
  );
}

const BARE = "h-full border-0 bg-transparent shadow-none focus-visible:ring-0 dark:bg-transparent dark:hover:bg-transparent";

/**
 * A filter over a long list (people, projects, clients, labels): the browser's own <select>,
 * which scrolls and searches well on a phone. Its options are <option> children; the empty
 * value means "no filter".
 */
export function FilterNativeSelect({
  label,
  value,
  onChange,
  children,
  active,
  className,
}: {
  label: string;
  value: string;
  onChange: (value: string) => void;
  children: ReactNode;
  /** Whether this filter narrows the list (it is outlined then). By default: when it has a value. */
  active?: boolean;
  className?: string;
}) {
  const id = useId();
  return (
    // A <select> is as wide as its longest option: one long client name must not stretch the row.
    <FilterBox label={label} htmlFor={id} active={active ?? value !== ""} className={cn("sm:max-w-72", className)}>
      <NativeSelect id={id} value={value} onChange={(event) => onChange(event.target.value)} wrapperClassName="h-full w-auto flex-1" className={cn(BARE, "pl-1.5")}>
        {children}
      </NativeSelect>
    </FilterBox>
  );
}

/**
 * A date as a filter: "Due from: 12/01/2027". The empty value means "no filter". `onChange`
 * is called once, when the date is whole (or emptied): filters usually live in the address
 * of the page, and a typed date would otherwise change it once per part.
 */
export function FilterDate({
  label,
  value,
  onChange,
  min,
  max,
  required,
  active,
  className,
}: {
  label: string;
  /** YYYY-MM-DD, or "" for no date. */
  value: string;
  onChange: (value: string) => void;
  min?: string;
  max?: string;
  required?: boolean;
  /** Whether this filter narrows the list. By default: when it has a date. A report that always has dates passes false for its usual period. */
  active?: boolean;
  className?: string;
}) {
  const id = useId();
  return (
    <FilterBox label={label} htmlFor={id} active={active ?? value !== ""} className={className}>
      <SavedDateInput
        id={id}
        value={value || null}
        onSave={(day) => onChange(day ?? "")}
        min={min || undefined}
        max={max || undefined}
        required={required}
        className={cn(BARE, "w-auto min-w-0 flex-1 pr-2 pl-1.5")}
      />
    </FilterBox>
  );
}
