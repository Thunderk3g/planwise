"use client";

import { useQuery } from "@tanstack/react-query";
import { useEffect, useRef, useState } from "react";

import { LabelChip } from "@/components/issue/bits";
import { Button } from "@/components/ui/button";
import { Input, Select } from "@/components/ui/input";
import { apiGet } from "@/lib/api";
import { PRIORITIES, TYPES } from "@/lib/issues";
import type { IssuePage, IssueType, Label, Status } from "@/lib/types";

type Common = { id?: string; disabled?: boolean; "aria-describedby"?: string };

export function StatusSelect({
  statuses,
  value,
  onChange,
  ...rest
}: Common & { statuses: Status[]; value: string; onChange: (id: string) => void }) {
  return (
    <Select {...rest} value={value} onChange={(e) => onChange(e.target.value)}>
      {statuses.map((s) => (
        <option key={s.id} value={s.id}>
          {s.name}
        </option>
      ))}
    </Select>
  );
}

export function PersonSelect({
  people,
  value,
  onChange,
  current,
  ...rest
}: Common & {
  people: { id: string; display_name: string }[];
  value: string | null;
  onChange: (id: string | null) => void;
  current?: { id: string; display_name: string } | null;
}) {
  const options = [...people];
  if (current && !options.some((p) => p.id === current.id)) {
    options.push({ id: current.id, display_name: `${current.display_name} (no longer a member)` });
  }
  return (
    <Select {...rest} value={value ?? ""} onChange={(e) => onChange(e.target.value || null)}>
      <option value="">Unassigned</option>
      {options.map((p) => (
        <option key={p.id} value={p.id}>
          {p.display_name}
        </option>
      ))}
    </Select>
  );
}

export function PrioritySelect({ value, onChange, ...rest }: Common & { value: number; onChange: (v: number) => void }) {
  return (
    <Select {...rest} value={String(value)} onChange={(e) => onChange(Number(e.target.value))}>
      {PRIORITIES.map((p) => (
        <option key={p.value} value={p.value}>
          {p.symbol} {p.label}
        </option>
      ))}
    </Select>
  );
}

export function TypeSelect({ value, onChange, ...rest }: Common & { value: IssueType; onChange: (v: IssueType) => void }) {
  return (
    <Select {...rest} value={value} onChange={(e) => onChange(e.target.value as IssueType)}>
      {TYPES.map((t) => (
        <option key={t.value} value={t.value}>
          {t.symbol} {t.label}
        </option>
      ))}
    </Select>
  );
}

export function DueDateInput({ value, onChange, ...rest }: Common & { value: string | null; onChange: (v: string | null) => void }) {
  return <Input {...rest} type="date" value={value ?? ""} onChange={(e) => onChange(e.target.value || null)} />;
}

export function EpicSelect({
  projectKey,
  value,
  onChange,
  excludeId,
  ...rest
}: Common & { projectKey: string; value: string | null; onChange: (id: string | null) => void; excludeId?: string }) {
  const epics = useQuery({
    queryKey: ["project", projectKey, "epics"],
    queryFn: () => apiGet<IssuePage>(`/projects/${projectKey}/issues?type=epic&sort=key&limit=200`),
    staleTime: 60_000,
  });
  return (
    <Select {...rest} value={value ?? ""} onChange={(e) => onChange(e.target.value || null)}>
      <option value="">No epic</option>
      {(epics.data?.items ?? [])
        .filter((e) => e.id !== excludeId)
        .map((e) => (
          <option key={e.id} value={e.id}>
            {e.key} {e.title}
          </option>
        ))}
    </Select>
  );
}

export function LabelPicker({
  labels,
  value,
  onChange,
  disabled,
}: {
  labels: Label[];
  value: string[];
  onChange: (ids: string[]) => void;
  disabled?: boolean;
}) {
  const [open, setOpen] = useState(false);
  const ref = useRef<HTMLDivElement>(null);
  useEffect(() => {
    if (!open) return;
    const close = (event: MouseEvent) => {
      if (ref.current && !ref.current.contains(event.target as Node)) setOpen(false);
    };
    document.addEventListener("mousedown", close);
    return () => document.removeEventListener("mousedown", close);
  }, [open]);
  const selected = labels.filter((l) => value.includes(l.id));
  return (
    <div className="relative" ref={ref}>
      <Button
        variant="outline"
        className="h-auto min-h-10 w-full flex-wrap justify-start gap-1 px-3 py-1.5"
        disabled={disabled}
        aria-expanded={open}
        onClick={() => setOpen((o) => !o)}
      >
        {selected.length ? selected.map((l) => <LabelChip key={l.id} label={l} />) : <span className="text-muted-foreground">No labels</span>}
      </Button>
      {open ? (
        <div className="absolute z-20 mt-1 max-h-64 w-full overflow-y-auto rounded-md border bg-card p-1 shadow-lg">
          {labels.length === 0 ? (
            <p className="px-2 py-1.5 text-sm text-muted-foreground">This project has no labels yet. Project admins add them in Settings.</p>
          ) : (
            labels.map((label) => (
              <label key={label.id} className="flex cursor-pointer items-center gap-2 rounded px-2 py-1.5 hover:bg-accent">
                <input
                  type="checkbox"
                  checked={value.includes(label.id)}
                  onChange={(e) =>
                    onChange(e.target.checked ? [...value, label.id] : value.filter((id) => id !== label.id))
                  }
                />
                <LabelChip label={label} />
              </label>
            ))
          )}
        </div>
      ) : null}
    </div>
  );
}
