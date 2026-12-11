"use client";

import { usePathname, useRouter, useSearchParams } from "next/navigation";
import type { ReactNode } from "react";

import { Button } from "@/components/ui/button";
import { NativeSelect } from "@/components/ui/native-select";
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

export function FilterSelect({ label, value, onChange, children }: { label: string; value: string; onChange: (v: string) => void; children: ReactNode }) {
  return (
    <label className="flex min-w-0 flex-col gap-1 text-xs font-medium text-muted-foreground">
      {label}
      <NativeSelect value={value} onChange={(e) => onChange(e.target.value)} wrapperClassName="h-9 w-full text-foreground sm:w-auto sm:min-w-36">
        {children}
      </NativeSelect>
    </label>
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
}: {
  values: Record<string, string>;
  set: (patch: Record<string, string | null>) => void;
  active: boolean;
  statuses?: Status[];
  labels?: Label[];
  people?: { id: string; display_name: string }[];
  extra?: ReactNode;
}) {
  return (
    <div className="mb-3 grid grid-cols-2 items-end gap-2 sm:flex sm:flex-wrap sm:gap-3" role="search" aria-label="Filters">
      {extra}
      {statuses ? (
        <FilterSelect label="Status" value={values.status} onChange={(v) => set({ status: v })}>
          <option value="">Any status</option>
          {statuses.map((s) => (
            <option key={s.id} value={s.id}>
              {s.name}
            </option>
          ))}
        </FilterSelect>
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
      <FilterSelect label="Type" value={values.type} onChange={(v) => set({ type: v })}>
        <option value="">Any type</option>
        {TYPES.map((t) => (
          <option key={t.value} value={t.value}>
            {t.label}
          </option>
        ))}
      </FilterSelect>
      <FilterSelect label="Priority" value={values.priority} onChange={(v) => set({ priority: v })}>
        <option value="">Any priority</option>
        {PRIORITIES.map((p) => (
          <option key={p.value} value={p.value}>
            {p.label}
          </option>
        ))}
      </FilterSelect>
      <label className="flex h-9 items-center gap-2 text-sm">
        <input type="checkbox" checked={values.open_only === "true"} onChange={(e) => set({ open_only: e.target.checked ? "true" : null })} />
        Hide done
      </label>
      {active ? (
        <Button variant="ghost" size="sm" onClick={() => set(Object.fromEntries(Object.keys(values).filter((k) => k !== "sort").map((k) => [k, null])))}>
          Clear filters
        </Button>
      ) : null}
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
