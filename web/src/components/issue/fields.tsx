"use client";

/**
 * The controls for an item's fields, shared by the item page and the Create dialog.
 *
 * Which kind of select (web/UI.md, "Selects"):
 * - Status, Priority and Type are short lists where a colour or an icon helps, so they are
 *   the shadcn (Radix) Select: a button with role "combobox" that opens a listbox.
 * - Assignee, Epic, Task list and Sprint can be long, so they are NativeSelect: a real
 *   <select>, which on a phone opens the system picker and can be searched by typing.
 */
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { ChevronDownIcon } from "lucide-react";
import { useId, useState } from "react";

import { ChoiceSelect, useHeldChoice } from "@/components/commit-inputs";
import { LabelChip, PriorityIcon, StatusDot, TypeIcon } from "@/components/issue/bits";
import { outlineKey } from "@/components/project/planning";
import { Button } from "@/components/ui/button";
import { Checkbox } from "@/components/ui/checkbox";
import { Input } from "@/components/ui/input";
import { Popover, PopoverContent, PopoverTrigger } from "@/components/ui/popover";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import { apiGet, apiPost, errorText } from "@/lib/api";
import { PRIORITIES, TYPES } from "@/lib/issues";
import type { Issue, IssuePage, IssueType, Label, Phase, Status, TaskList } from "@/lib/types";

/** What a Field or Detail hands to its control. */
type Common = { id?: string; disabled?: boolean; "aria-describedby"?: string; "aria-invalid"?: boolean };

export function StatusSelect({
  statuses,
  value,
  onChange,
  disabled,
  ...trigger
}: Common & { statuses: Status[]; value: string; onChange: (id: string) => void }) {
  const held = useHeldChoice(value, onChange);
  return (
    <Select {...held.select} disabled={disabled}>
      <SelectTrigger {...trigger} {...held.trigger}>
        <SelectValue />
      </SelectTrigger>
      <SelectContent>
        {statuses.map((status) => (
          <SelectItem key={status.id} value={status.id}>
            <StatusDot category={status.category} />
            {status.name}
          </SelectItem>
        ))}
      </SelectContent>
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

export function PrioritySelect({ value, onChange, disabled, ...trigger }: Common & { value: number; onChange: (v: number) => void }) {
  const held = useHeldChoice(String(value), (next) => onChange(Number(next)));
  return (
    <Select {...held.select} disabled={disabled}>
      <SelectTrigger {...trigger} {...held.trigger}>
        <SelectValue />
      </SelectTrigger>
      <SelectContent>
        {PRIORITIES.map((p) => (
          <SelectItem key={p.value} value={String(p.value)}>
            <PriorityIcon priority={p.value} decorative />
            {p.label}
          </SelectItem>
        ))}
      </SelectContent>
    </Select>
  );
}

export function TypeSelect({ value, onChange, disabled, ...trigger }: Common & { value: IssueType; onChange: (v: IssueType) => void }) {
  const held = useHeldChoice(value, (next) => onChange(next as IssueType));
  return (
    <Select {...held.select} disabled={disabled}>
      <SelectTrigger {...trigger} {...held.trigger}>
        <SelectValue />
      </SelectTrigger>
      <SelectContent>
        {TYPES.map((t) => (
          <SelectItem key={t.value} value={t.value}>
            <TypeIcon type={t.value} decorative />
            {t.label}
          </SelectItem>
        ))}
      </SelectContent>
    </Select>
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
        <Button variant="outline" disabled={busy || !name.trim()} onClick={create}>
          {busy ? "Adding…" : "Add"}
        </Button>
        <Button variant="ghost" onClick={onCancel}>
          Cancel
        </Button>
      </div>
      {error ? (
        <p role="alert" className="text-sm text-destructive">
          {error}
        </p>
      ) : null}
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

/**
 * Choose any number of labels: a button that shows the chosen ones and opens a list of tick
 * boxes. Each tick saves at once; the list stays open so several can be chosen in one go.
 */
export function LabelPicker({
  labels,
  value,
  onChange,
  disabled,
  id,
  ...rest
}: Common & {
  labels: Label[];
  value: string[];
  onChange: (ids: string[]) => void;
}) {
  const listId = useId();
  const selected = labels.filter((l) => value.includes(l.id));
  return (
    <Popover>
      <PopoverTrigger asChild>
        <Button
          {...rest}
          id={id}
          variant="outline"
          disabled={disabled}
          aria-describedby={[rest["aria-describedby"], `${listId}-chosen`].filter(Boolean).join(" ")}
          className="h-auto min-h-9 w-full justify-between gap-2 border-input px-3 py-1.5 font-normal"
        >
          <span id={`${listId}-chosen`} className="flex min-w-0 flex-wrap gap-1">
            {selected.length ? selected.map((l) => <LabelChip key={l.id} label={l} />) : <span className="text-muted-foreground">No labels</span>}
          </span>
          <ChevronDownIcon aria-hidden className="text-muted-foreground" />
        </Button>
      </PopoverTrigger>
      <PopoverContent align="start" className="max-h-72 w-(--radix-popover-trigger-width) min-w-56 overflow-y-auto p-1">
        {labels.length === 0 ? (
          <p className="px-2 py-1.5 text-sm text-muted-foreground">This project has no labels yet. Project admins add them in Settings.</p>
        ) : (
          <ul role="list" aria-label="Labels">
            {labels.map((label) => (
              <li key={label.id}>
                <label className="flex cursor-pointer items-center gap-2.5 rounded-sm px-2 py-1.5 hover:bg-accent has-focus-visible:bg-accent">
                  <Checkbox
                    checked={value.includes(label.id)}
                    onCheckedChange={(checked) => onChange(checked === true ? [...value, label.id] : value.filter((v) => v !== label.id))}
                  />
                  <LabelChip label={label} />
                </label>
              </li>
            ))}
          </ul>
        )}
      </PopoverContent>
    </Popover>
  );
}
