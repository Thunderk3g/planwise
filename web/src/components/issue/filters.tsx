"use client";

/**
 * The filters above a list of items (the List tab, Search): which filters there are, how
 * they look, and how they are kept in the address of the page.
 */
import { usePathname, useRouter, useSearchParams } from "next/navigation";
import type { ReactNode } from "react";

import { FilterBar, FilterNativeSelect, FilterSelect } from "@/components/filter-bar";
import { SwitchField } from "@/components/form";
import { PriorityIcon, StatusDot, TypeIcon } from "@/components/issue/bits";
import { PRIORITIES, TYPES } from "@/lib/issues";
import type { Label, Status } from "@/lib/types";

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
  const count = Object.entries(values).filter(([key, value]) => key !== "sort" && key !== "q" && value).length;
  return (
    <FilterBar
      label="Filters"
      collapsible
      count={count}
      active={active}
      onClear={() => set(Object.fromEntries(Object.keys(values).filter((k) => k !== "sort").map((k) => [k, null])))}
    >
      {extra}
      {statuses ? (
        <FilterSelect
          label="Status"
          allLabel="Any status"
          value={values.status || null}
          onValueChange={(v) => set({ status: v })}
          options={statuses.map((s) => ({ value: s.id, label: s.name, icon: <StatusDot category={s.category} /> }))}
        />
      ) : null}
      <FilterNativeSelect label="Assignee" value={values.assignee} onChange={(v) => set({ assignee: v })}>
        <option value="">Anyone</option>
        <option value="me">Me</option>
        <option value="none">Unassigned</option>
        {(people ?? []).map((p) => (
          <option key={p.id} value={p.id}>
            {p.display_name}
          </option>
        ))}
      </FilterNativeSelect>
      {labels ? (
        <FilterNativeSelect label="Label" value={values.label} onChange={(v) => set({ label: v })}>
          <option value="">Any label</option>
          {labels.map((l) => (
            <option key={l.id} value={l.id}>
              {l.name}
            </option>
          ))}
        </FilterNativeSelect>
      ) : null}
      <FilterSelect
        label="Type"
        allLabel="Any type"
        value={values.type || null}
        onValueChange={(v) => set({ type: v })}
        options={TYPES.map((t) => ({ value: t.value, label: t.label, icon: <TypeIcon type={t.value} decorative /> }))}
      />
      <FilterSelect
        label="Priority"
        allLabel="Any priority"
        value={values.priority || null}
        onValueChange={(v) => set({ priority: v })}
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
