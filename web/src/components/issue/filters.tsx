"use client";

/**
 * The filters above a list of items (the List tab, Search): which filters there are, how
 * they look, and how they are kept in the address of the page.
 */
import { ChevronDownIcon, SlidersHorizontalIcon } from "lucide-react";
import { usePathname, useRouter, useSearchParams } from "next/navigation";
import { useId, useState, type ReactNode } from "react";

import { FilterBar } from "@/components/filter-bar";
import { SwitchField } from "@/components/form";
import { PriorityIcon, StatusDot, TypeIcon } from "@/components/issue/bits";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { NativeSelect } from "@/components/ui/native-select";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import { PRIORITIES, TYPES } from "@/lib/issues";
import type { Label, Status } from "@/lib/types";
import { cn } from "@/lib/utils";

/** Filters live in the URL, so a filtered list can be bookmarked or shared. */
export function useUrlFilters(keys: string[]) {
  const params = useSearchParams();
  const router = useRouter();
  const pathname = usePathname();
  const values: Record<string, string> = {};
  for (const key of keys) values[key] = params.get(key) ?? "";
  const set = (patch: Record<string, string | null>) => {
    const next = new URLSearchParams(params);
    for (const [key, value] of Object.entries(patch)) {
      if (value) next.set(key, value);
      else next.delete(key);
    }
    const query = next.toString();
    router.replace(query ? `${pathname}?${query}` : pathname, { scroll: false });
  };
  const active = keys.some((key) => key !== "sort" && values[key]);
  return { values, set, active, params };
}

export const FILTER_KEYS = ["status", "assignee", "label", "type", "priority", "open_only", "sprint", "sort"];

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
      <label htmlFor={htmlFor} className="shrink-0 pl-3 text-base whitespace-nowrap text-muted-foreground md:text-sm">
        {label}:
      </label>
      {children}
    </div>
  );
}

const BARE = "h-full border-0 bg-transparent shadow-none focus-visible:ring-0 dark:bg-transparent dark:hover:bg-transparent";

/**
 * A filter over a long list (people, projects, labels, saved searches): the browser's own
 * <select>, which scrolls and searches well on a phone. Its options are <option> children;
 * the empty value means "no filter".
 */
export function FilterSelect({ label, value, onChange, children, className }: { label: string; value: string; onChange: (v: string) => void; children: ReactNode; className?: string }) {
  const id = useId();
  return (
    <FilterBox label={label} htmlFor={id} active={value !== ""} className={className}>
      <NativeSelect id={id} value={value} onChange={(e) => onChange(e.target.value)} wrapperClassName="h-full w-auto flex-1" className={cn(BARE, "pl-1.5")}>
        {children}
      </NativeSelect>
    </FilterBox>
  );
}

/** A date as a filter: "Due from: 12/01/2027". The empty value means "no filter". */
export function FilterDate({ label, value, onChange, className }: { label: string; value: string; onChange: (v: string) => void; className?: string }) {
  const id = useId();
  return (
    <FilterBox label={label} htmlFor={id} active={value !== ""} className={className}>
      <Input id={id} type="date" value={value} onChange={(e) => onChange(e.target.value)} className={cn(BARE, "w-auto min-w-0 flex-1 pr-2 pl-1.5")} />
    </FilterBox>
  );
}

// Radix Select does not allow an item with an empty value, so "no filter" gets a stand-in.
const ANY = "__any__";

/**
 * A filter over a short, fixed list, where each choice has a dot or an icon (status, type,
 * priority). The same look as FilterSelect in components/filter-bar.tsx; the empty value
 * means "no filter", as it does in the URL.
 */
function ChoiceFilter({
  label,
  value,
  onChange,
  anyLabel,
  options,
}: {
  label: string;
  value: string;
  onChange: (v: string) => void;
  anyLabel: string;
  options: { value: string; label: string; icon?: ReactNode }[];
}) {
  return (
    <Select value={value || ANY} onValueChange={(next) => onChange(next === ANY ? "" : next)}>
      <SelectTrigger size="sm" aria-label={label} className={cn("h-9 w-full max-w-full sm:w-auto sm:min-w-36 md:h-8", value && "border-primary")}>
        <span className="flex min-w-0 items-center gap-1.5 [&>[data-slot=select-value]]:flex [&>[data-slot=select-value]]:min-w-0 [&>[data-slot=select-value]]:items-center [&>[data-slot=select-value]]:gap-1.5">
          <span className="text-muted-foreground">{label}:</span>
          <SelectValue />
        </span>
      </SelectTrigger>
      <SelectContent>
        <SelectItem value={ANY}>{anyLabel}</SelectItem>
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

export function IssueFilters({
  values,
  set,
  active,
  statuses,
  labels,
  people,
  extra,
  after,
}: {
  values: Record<string, string>;
  set: (patch: Record<string, string | null>) => void;
  active: boolean;
  statuses?: Status[];
  labels?: Label[];
  people?: { id: string; display_name: string }[];
  /** More filters, before the usual ones (Search: the project). */
  extra?: ReactNode;
  /** More filters, after the usual ones and before "Hide done" (Search: the due dates). */
  after?: ReactNode;
}) {
  // A phone shows the filters only when asked: stacked, they would push the list off the screen.
  const [open, setOpen] = useState(false);
  const id = useId();
  const count = Object.entries(values).filter(([key, value]) => key !== "sort" && key !== "q" && value).length;
  return (
    <div className="mb-4 flex min-w-0 flex-col gap-2">
      <Button variant="outline" size="sm" className="self-start sm:hidden" aria-expanded={open} aria-controls={id} onClick={() => setOpen((v) => !v)}>
        <SlidersHorizontalIcon aria-hidden />
        Filters
        {count ? <Badge variant="default">{count}</Badge> : null}
        <ChevronDownIcon aria-hidden className={cn("text-muted-foreground transition-transform", open && "rotate-180")} />
      </Button>
      <div id={id} className={cn(!open && "max-sm:hidden")}>
        <FilterBar
          label="Filters"
          active={active}
          onClear={() => set(Object.fromEntries(Object.keys(values).filter((k) => k !== "sort").map((k) => [k, null])))}
          className="mb-0 grid grid-cols-1 sm:flex"
        >
          {extra}
          {statuses ? (
            <ChoiceFilter
              label="Status"
              anyLabel="Any status"
              value={values.status}
              onChange={(v) => set({ status: v })}
              options={statuses.map((s) => ({ value: s.id, label: s.name, icon: <StatusDot category={s.category} /> }))}
            />
          ) : null}
          <FilterSelect label="Assignee" value={values.assignee} onChange={(v) => set({ assignee: v })}>
            <option value="">Anyone</option>
            <option value="me">Me</option>
            <option value="none">Unassigned</option>
            {(people ?? []).map((p) => (
              <option key={p.id} value={p.id}>
                {p.display_name}
              </option>
            ))}
          </FilterSelect>
          {labels ? (
            <FilterSelect label="Label" value={values.label} onChange={(v) => set({ label: v })}>
              <option value="">Any label</option>
              {labels.map((l) => (
                <option key={l.id} value={l.id}>
                  {l.name}
                </option>
              ))}
            </FilterSelect>
          ) : null}
          <ChoiceFilter
            label="Type"
            anyLabel="Any type"
            value={values.type}
            onChange={(v) => set({ type: v })}
            options={TYPES.map((t) => ({ value: t.value, label: t.label, icon: <TypeIcon type={t.value} decorative /> }))}
          />
          <ChoiceFilter
            label="Priority"
            anyLabel="Any priority"
            value={values.priority}
            onChange={(v) => set({ priority: v })}
            options={PRIORITIES.map((p) => ({ value: String(p.value), label: p.label, icon: <PriorityIcon priority={p.value} decorative /> }))}
          />
          {after}
          <SwitchField
            label="Hide done"
            checked={values.open_only === "true"}
            onCheckedChange={(checked) => set({ open_only: checked ? "true" : null })}
            className="min-h-8 items-center"
          />
        </FilterBar>
      </div>
    </div>
  );
}

/** URL filter values -> API query string. */
export function filterParams(values: Record<string, string>, defaults: Record<string, string> = {}) {
  const params = new URLSearchParams();
  for (const [key, value] of Object.entries({ ...defaults, ...Object.fromEntries(Object.entries(values).filter(([, v]) => v)) })) {
    if (value) params.set(key, value);
  }
  return params;
}
