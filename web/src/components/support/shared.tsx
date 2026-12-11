"use client";

/** Pieces shared by the support pages' tabs (docs/support-operations.md 5-7). */
import { useQuery } from "@tanstack/react-query";
import type { ReactNode } from "react";

import { SavedDateInput } from "@/components/commit-inputs";
import { Field, type FieldControlProps } from "@/components/form";
import { useClients } from "@/components/tickets/client-data";
import { NativeSelect } from "@/components/ui/native-select";
import { TableCell } from "@/components/ui/table";
import { apiGet } from "@/lib/api";
import { NO_CLIENT } from "@/lib/tickets";
import type { ClientRef, SupportOverview } from "@/lib/types";
import { cn } from "@/lib/utils";

export type Desk = { key: string; name: string };

export function overviewKey(from: string, to: string) {
  return ["support", "overview", from, to] as const;
}

export function overviewPath(from: string, to: string) {
  const search = new URLSearchParams();
  if (from) search.set("from", from);
  if (to) search.set("to", to);
  const query = search.toString();
  return `/support/overview${query ? `?${query}` : ""}`;
}

export function useOverview(from: string, to: string, enabled = true) {
  return useQuery({
    queryKey: overviewKey(from, to),
    queryFn: () => apiGet<SupportOverview>(overviewPath(from, to)),
    enabled,
  });
}

/**
 * Service desks the person can see, by name: one short list from the server. It used to be put
 * together here from the whole project list and an all-time overview, on every support tab.
 */
export function useDesks(): { desks: Desk[]; isPending: boolean } {
  const desks = useQuery({ queryKey: ["support", "desks"], queryFn: () => apiGet<Desk[]>("/support/desks") });
  return { desks: desks.data ?? [], isPending: desks.isPending };
}

/**
 * A filter with its name above it, for the ones a Select cannot be (a date, a long list of
 * people or clients). Put them in a FilterBar with `className="items-end"`.
 */
export function FilterField({ label, children, className }: { label: string; children: (props: FieldControlProps) => ReactNode; className?: string }) {
  return (
    <Field compact label={label} className={cn("w-full min-[420px]:w-auto", className)}>
      {children}
    </Field>
  );
}

export function DateFilter({
  label,
  value,
  onChange,
  required,
  min,
  max,
}: {
  label: string;
  value: string;
  onChange: (value: string) => void;
  required?: boolean;
  min?: string;
  max?: string;
}) {
  return (
    <FilterField label={label}>
      {/* The filters are in the address: one change when the date is whole, not one per typed part. */}
      {(props) => (
        <SavedDateInput
          {...props}
          className={cn("h-8 min-[420px]:w-40", value && "border-primary")}
          value={value || null}
          required={required}
          min={min || undefined}
          max={max || undefined}
          onSave={(day) => onChange(day ?? "")}
        />
      )}
    </FilterField>
  );
}

/**
 * "All clients", optionally "No client", then the active clients. `known` adds clients seen in a
 * report that are no longer active, so choosing one of them still shows its name.
 */
export function ClientFilter({
  value,
  onChange,
  allowNone = true,
  known = [],
}: {
  value: string;
  onChange: (value: string) => void;
  allowNone?: boolean;
  known?: (ClientRef | null)[];
}) {
  const active = useClients();
  const clients = [...(active.data ?? [])];
  for (const client of known) {
    if (client && !clients.some((c) => c.id === client.id)) clients.push({ id: client.id, name: `${client.name} (inactive)` });
  }
  return (
    <FilterField label="Client">
      {(props) => (
        <NativeSelect
          {...props}
          size="sm"
          wrapperClassName="min-[420px]:w-48"
          className={cn(value && "border-primary")}
          value={value}
          onChange={(e) => onChange(e.target.value)}
        >
          <option value="">All clients</option>
          {allowNone ? <option value={NO_CLIENT}>No client</option> : null}
          {clients.map((c) => (
            <option key={c.id} value={c.id}>
              {c.name}
            </option>
          ))}
        </NativeSelect>
      )}
    </FilterField>
  );
}

/** A number cell, right-aligned; a breached count above zero is shown in red and bold. */
export function NumberCell({ value, danger = false, className }: { value: ReactNode; danger?: boolean; className?: string }) {
  return <TableCell className={cn("px-3 py-2.5 text-right tabular-nums", danger && "font-semibold text-destructive", className)}>{value}</TableCell>;
}
