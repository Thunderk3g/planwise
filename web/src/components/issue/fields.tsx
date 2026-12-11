"use client";

import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useEffect, useRef, useState } from "react";

import { ChoiceSelect } from "@/components/commit-inputs";
import { LabelChip } from "@/components/issue/bits";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { outlineKey } from "@/components/project/planning";
import { apiGet, apiPost, errorText } from "@/lib/api";
import { PRIORITIES, TYPES } from "@/lib/issues";
import type { Issue, IssuePage, IssueType, Label, Phase, Status, TaskList } from "@/lib/types";

type Common = { id?: string; disabled?: boolean; "aria-describedby"?: string };

export function StatusSelect({
  statuses,
  value,
  onChange,
  ...rest
}: Common & { statuses: Status[]; value: string; onChange: (id: string) => void }) {
  return (
    <ChoiceSelect {...rest} value={value} onChoose={onChange}>
      {statuses.map((s) => (
        <option key={s.id} value={s.id}>
          {s.name}
        </option>
      ))}
    </ChoiceSelect>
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
    <ChoiceSelect {...rest} value={value ?? ""} onChoose={(id) => onChange(id || null)}>
      <option value="">Unassigned</option>
      {options.map((p) => (
        <option key={p.id} value={p.id}>
          {p.display_name}
        </option>
      ))}
    </ChoiceSelect>
  );
}

export function PrioritySelect({ value, onChange, ...rest }: Common & { value: number; onChange: (v: number) => void }) {
  return (
    <ChoiceSelect {...rest} value={String(value)} onChoose={(priority) => onChange(Number(priority))}>
      {PRIORITIES.map((p) => (
        <option key={p.value} value={p.value}>
          {p.symbol} {p.label}
        </option>
      ))}
    </ChoiceSelect>
  );
}

export function TypeSelect({ value, onChange, ...rest }: Common & { value: IssueType; onChange: (v: IssueType) => void }) {
  return (
    <ChoiceSelect {...rest} value={value} onChoose={(type) => onChange(type as IssueType)}>
      {TYPES.map((t) => (
        <option key={t.value} value={t.value}>
          {t.symbol} {t.label}
        </option>
      ))}
    </ChoiceSelect>
  );
}

/** A due date inside a form that has its own save button. A date that saves by itself is a SavedDateInput. */
export function DueDateInput({ value, onChange, ...rest }: Common & { value: string | null; onChange: (v: string | null) => void }) {
  return <Input {...rest} type="date" value={value ?? ""} onChange={(e) => onChange(e.target.value || null)} />;
}

const NEW = "__new__";

/**
 * A name typed in place, for the "+ New task list" and "+ Create epic" options. Enter creates
 * it without submitting the surrounding form; Escape cancels.
 */
function InlineCreate({
  label,
  placeholder,
  busy,
  error,
  onCreate,
  onCancel,
}: {
  label: string;
  placeholder: string;
  busy: boolean;
  error: string | null;
  onCreate: (name: string) => void;
  onCancel: () => void;
}) {
  const [name, setName] = useState("");
  const create = () => name.trim() && onCreate(name.trim());
  return (
    <div className="flex flex-col gap-1.5">
      <div className="flex gap-2">
        <Input
          aria-label={label}
          placeholder={placeholder}
          value={name}
          maxLength={120}
          autoFocus
          onChange={(e) => setName(e.target.value)}
          onKeyDown={(e) => {
            if (e.key === "Enter") {
              e.preventDefault();
              create();
            } else if (e.key === "Escape") {
              e.preventDefault();
              e.stopPropagation();
              onCancel();
            }
          }}
        />
        <Button type="button" size="sm" className="h-9" disabled={busy || !name.trim()} onClick={create}>
          {busy ? "Adding…" : "Add"}
        </Button>
        <Button type="button" size="sm" variant="ghost" className="h-9" onClick={onCancel}>
          Cancel
        </Button>
      </div>
      {error ? <p className="text-sm text-danger">{error}</p> : null}
    </div>
  );
}

/** Task lists (optionally inside a phase), with "+ New task list" (F-03). */
export function TaskListSelect({
  projectKey,
  lists,
  phases,
  value,
  onChange,
  canCreate = true,
  ...rest
}: Common & {
  projectKey: string;
  lists: Pick<TaskList, "id" | "name" | "phase_id">[];
  phases: Pick<Phase, "id" | "name">[];
  value: string | null;
  onChange: (id: string | null) => void;
  canCreate?: boolean;
}) {
  const queryClient = useQueryClient();
  const [adding, setAdding] = useState(false);
  const create = useMutation({
    mutationFn: (name: string) => apiPost<TaskList>(`/projects/${projectKey}/task-lists`, { name }),
    onSuccess: async (list) => {
      await queryClient.invalidateQueries({ queryKey: outlineKey(projectKey) });
      setAdding(false);
      onChange(list.id);
    },
  });
  if (adding) {
    return (
      <InlineCreate
        label="Name of the new task list"
        placeholder="For example: Design, Testing, Launch"
        busy={create.isPending}
        error={create.error ? errorText(create.error) : null}
        onCreate={(name) => create.mutate(name)}
        onCancel={() => setAdding(false)}
      />
    );
  }
  return (
    <ChoiceSelect
      {...rest}
      value={value ?? ""}
      onChoose={(id) => {
        if (id === NEW) setAdding(true);
        else onChange(id || null);
      }}
    >
      <option value="">No task list</option>
      {lists.map((list) => {
        const phase = phases.find((p) => p.id === list.phase_id);
        return (
          <option key={list.id} value={list.id}>
            {phase ? `${phase.name} / ` : ""}
            {list.name}
          </option>
        );
      })}
      {canCreate ? <option value={NEW}>+ New task list…</option> : null}
    </ChoiceSelect>
  );
}

/** Epics of the project, with "+ Create epic" (F-04). */
export function EpicSelect({
  projectKey,
  value,
  onChange,
  excludeId,
  canCreate = true,
  ...rest
}: Common & { projectKey: string; value: string | null; onChange: (id: string | null) => void; excludeId?: string; canCreate?: boolean }) {
  const queryClient = useQueryClient();
  const epicsKey = ["project", projectKey, "epics"];
  const epics = useQuery({
    queryKey: epicsKey,
    queryFn: () => apiGet<IssuePage>(`/projects/${projectKey}/issues?type=epic&sort=key&limit=200`),
    staleTime: 60_000,
  });
  const [adding, setAdding] = useState(false);
  const create = useMutation({
    mutationFn: (title: string) => apiPost<Issue>(`/projects/${projectKey}/issues`, { title, type: "epic" }),
    onSuccess: async (epic) => {
      await queryClient.invalidateQueries({ queryKey: epicsKey });
      void queryClient.invalidateQueries({ queryKey: ["issues"] });
      setAdding(false);
      onChange(epic.id);
    },
  });
  if (adding) {
    return (
      <InlineCreate
        label="Title of the new epic"
        placeholder="A bigger goal, for example: Launch the website"
        busy={create.isPending}
        error={create.error ? errorText(create.error) : null}
        onCreate={(title) => create.mutate(title)}
        onCancel={() => setAdding(false)}
      />
    );
  }
  return (
    <ChoiceSelect
      {...rest}
      value={value ?? ""}
      onChoose={(id) => {
        if (id === NEW) setAdding(true);
        else onChange(id || null);
      }}
    >
      <option value="">No epic</option>
      {(epics.data?.items ?? [])
        .filter((e) => e.id !== excludeId)
        .map((e) => (
          <option key={e.id} value={e.id}>
            {e.key} {e.title}
          </option>
        ))}
      {canCreate ? <option value={NEW}>+ Create epic…</option> : null}
    </ChoiceSelect>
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
