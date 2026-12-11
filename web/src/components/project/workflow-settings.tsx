"use client";

import { useMutation, useQueryClient } from "@tanstack/react-query";
import { ArrowDownIcon, ArrowUpIcon, PlusIcon, Trash2Icon } from "lucide-react";
import { useState } from "react";

import { useHeldChoice } from "@/components/commit-inputs";
import { ConfirmDialog, useConfirm } from "@/components/confirm-dialog";
import { Field, FormSection } from "@/components/form";
import { LabelChip, StatusDot } from "@/components/issue/bits";
import { EmptyState, ErrorState } from "@/components/page";
import { useProject } from "@/components/project/context";
import { useLabels, useStatuses } from "@/components/project/data";
import { SettingsList, SettingsListSkeleton } from "@/components/project/settings-bits";
import { SettingsSection } from "@/components/settings";
import { Alert } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { NativeSelect } from "@/components/ui/native-select";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import { Tooltip, TooltipContent, TooltipTrigger } from "@/components/ui/tooltip";
import { apiDelete, apiPatch, apiPost, apiPut, errorText } from "@/lib/api";
import { CATEGORY_LABEL, LABEL_COLORS } from "@/lib/issues";
import { notify } from "@/lib/notify";
import type { Category, Status } from "@/lib/types";
import { cn } from "@/lib/utils";

const CATEGORIES: Category[] = ["todo", "in_progress", "done"];

function items(count: number | undefined) {
  const n = count ?? 0;
  return `${n} ${n === 1 ? "item" : "items"}`;
}

/** To Do, In Progress or Done, each with its colour. */
function CategorySelect({
  value,
  onValueChange,
  disabled,
  size,
  className,
  ...trigger
}: {
  value: Category;
  onValueChange: (category: Category) => void;
  disabled?: boolean;
  size?: "sm" | "default";
  className?: string;
  id?: string;
  "aria-label"?: string;
  "aria-describedby"?: string;
  "aria-invalid"?: boolean;
}) {
  // In a row it saves at once: letters typed on the closed button must not save each option they pass.
  const held = useHeldChoice(value, (next) => onValueChange(next as Category));
  return (
    <Select {...held.select} disabled={disabled}>
      <SelectTrigger size={size} className={className} {...trigger} {...held.trigger}>
        <SelectValue />
      </SelectTrigger>
      <SelectContent>
        {CATEGORIES.map((c) => (
          <SelectItem key={c} value={c}>
            <StatusDot category={c} />
            {CATEGORY_LABEL[c]}
          </SelectItem>
        ))}
      </SelectContent>
    </Select>
  );
}

/** An icon-only button with a tooltip that says what it does. */
function IconButton({ label, disabled, onClick, children }: { label: string; disabled?: boolean; onClick: () => void; children: React.ReactNode }) {
  return (
    <Tooltip>
      <TooltipTrigger asChild>
        <Button size="icon-sm" variant="ghost" aria-label={label} disabled={disabled} onClick={onClick}>
          {children}
        </Button>
      </TooltipTrigger>
      <TooltipContent>{label}</TooltipContent>
    </Tooltip>
  );
}

export function StatusesSettings() {
  const { project } = useProject();
  const queryClient = useQueryClient();
  const statuses = useStatuses(project.key);
  const refresh = () => {
    void queryClient.invalidateQueries({ queryKey: ["project", project.key, "statuses"] });
    void queryClient.invalidateQueries({ queryKey: ["issues"] });
    void queryClient.invalidateQueries({ queryKey: ["board", project.key] });
  };
  const [name, setName] = useState("");
  const [category, setCategory] = useState<Category>("in_progress");
  const [deleting, setDeleting] = useState<Status | null>(null);
  const create = useMutation({
    mutationFn: () => apiPost(`/projects/${project.key}/statuses`, { name, category }),
    onSuccess: () => {
      setName("");
      refresh();
      notify.success("Status added.");
    },
  });
  const update = useMutation({
    mutationFn: ({ id, changes }: { id: string; changes: Partial<Status> }) => apiPatch(`/projects/${project.key}/statuses/${id}`, changes),
    onSuccess: refresh,
  });
  const reorder = useMutation({
    mutationFn: (ids: string[]) => apiPut(`/projects/${project.key}/statuses/order`, { status_ids: ids }),
    onSuccess: refresh,
  });
  const error = create.error ?? update.error ?? reorder.error;
  const disabled = project.is_archived;
  const title = "Statuses";
  const description =
    "The columns of the board: the first status here is the column on the left. Each belongs to a category: To Do, In Progress or Done. A project always keeps at least one To Do and one Done status.";

  if (statuses.isPending) {
    return (
      <SettingsSection title={title} description={description}>
        <SettingsListSkeleton rows={4} label="Loading the statuses" />
      </SettingsSection>
    );
  }
  if (statuses.error) {
    return (
      <SettingsSection title={title} description={description}>
        <ErrorState error={statuses.error} onRetry={() => void statuses.refetch()} />
      </SettingsSection>
    );
  }
  const list = statuses.data;
  const move = (index: number, delta: number) => {
    const ids = list.map((s) => s.id);
    const [item] = ids.splice(index, 1);
    ids.splice(index + delta, 0, item);
    reorder.mutate(ids, { onSuccess: () => notify.success("Order of statuses saved.", { id: "status-order" }) });
  };

  return (
    <SettingsSection title={title} description={description}>
      {error ? <Alert variant="destructive">{errorText(error)}</Alert> : null}
      <SettingsList aria-label="Statuses, in the order of the board's columns">
        {list.map((status, index) => (
          <li key={status.id} className="flex flex-wrap items-center gap-2 px-3 py-2">
            <Input
              aria-label={`Name of ${status.name}`}
              defaultValue={status.name}
              key={status.name}
              className="min-w-36 flex-1 sm:max-w-52"
              disabled={disabled}
              onBlur={(e) => {
                const value = e.target.value.trim();
                if (value && value !== status.name) update.mutate({ id: status.id, changes: { name: value } }, { onSuccess: () => notify.success("Status renamed.") });
              }}
            />
            <CategorySelect
              aria-label={`Category of ${status.name}`}
              className="w-40"
              value={status.category}
              disabled={disabled}
              onValueChange={(next) => update.mutate({ id: status.id, changes: { category: next } }, { onSuccess: () => notify.success("Category saved.") })}
            />
            <span className="text-sm whitespace-nowrap text-muted-foreground">{items(status.issue_count)}</span>
            <span className="ml-auto flex items-center gap-1">
              <IconButton label={`Move ${status.name} up`} disabled={disabled || reorder.isPending || index === 0} onClick={() => move(index, -1)}>
                <ArrowUpIcon aria-hidden />
              </IconButton>
              <IconButton label={`Move ${status.name} down`} disabled={disabled || reorder.isPending || index === list.length - 1} onClick={() => move(index, 1)}>
                <ArrowDownIcon aria-hidden />
              </IconButton>
              <IconButton label={`Delete ${status.name}`} disabled={disabled} onClick={() => setDeleting(status)}>
                <Trash2Icon aria-hidden className="text-destructive" />
              </IconButton>
            </span>
          </li>
        ))}
      </SettingsList>
      <form
        className="border-t pt-4"
        onSubmit={(e) => {
          e.preventDefault();
          create.mutate();
        }}
      >
        <FormSection title="Add a status">
          <div className="grid gap-4 sm:grid-cols-[minmax(0,1fr)_11rem]">
            <Field label="New status">
              {(props) => <Input {...props} value={name} onChange={(e) => setName(e.target.value)} placeholder="For example: Review" disabled={disabled} required />}
            </Field>
            <Field label="Category">
              {(props) => <CategorySelect {...props} value={category} onValueChange={setCategory} disabled={disabled} />}
            </Field>
          </div>
          <div>
            <Button type="submit" disabled={disabled || create.isPending}>
              <PlusIcon aria-hidden />
              {create.isPending ? "Adding…" : "Add status"}
            </Button>
          </div>
        </FormSection>
      </form>
      {deleting ? <DeleteStatus status={deleting} others={list.filter((s) => s.id !== deleting.id)} onClose={() => setDeleting(null)} onDone={refresh} /> : null}
    </SettingsSection>
  );
}

function DeleteStatus({ status, others, onClose, onDone }: { status: Status; others: Status[]; onClose: () => void; onDone: () => void }) {
  const { project } = useProject();
  const [target, setTarget] = useState(others[0]?.id ?? "");
  const used = (status.issue_count ?? 0) > 0;
  const remove = useMutation({
    mutationFn: () => apiDelete(`/projects/${project.key}/statuses/${status.id}${used ? `?move_to=${target}` : ""}`),
    onSuccess: () => {
      onDone();
      onClose();
      notify.success("Status deleted.");
    },
  });
  return (
    <ConfirmDialog
      open
      onOpenChange={(open) => {
        if (!open) onClose();
      }}
      title={`Delete “${status.name}”?`}
      description={
        used
          ? "Its column leaves the board. Choose where its items go first. This cannot be undone."
          : "No items use this status. Its column leaves the board. This cannot be undone."
      }
      confirmLabel="Delete status"
      destructive
      pending={remove.isPending}
      error={remove.error}
      onConfirm={() => remove.mutate()}
    >
      {used ? (
        <Field label={`Move its ${items(status.issue_count)} to`}>
          {(props) => (
            <NativeSelect {...props} value={target} onChange={(e) => setTarget(e.target.value)}>
              {others.map((s) => (
                <option key={s.id} value={s.id}>
                  {s.name}
                </option>
              ))}
            </NativeSelect>
          )}
        </Field>
      ) : null}
    </ConfirmDialog>
  );
}

function colourName(colour: string) {
  if (colour === "gray") return "Grey";
  return colour.charAt(0).toUpperCase() + colour.slice(1);
}

/** One of the nine label colours, each shown as a swatch beside its name. */
function ColourSelect({
  value,
  onValueChange,
  disabled,
  className,
  ...trigger
}: {
  value: string;
  onValueChange: (colour: string) => void;
  disabled?: boolean;
  className?: string;
  id?: string;
  "aria-label"?: string;
  "aria-describedby"?: string;
  "aria-invalid"?: boolean;
}) {
  const held = useHeldChoice(value, onValueChange);
  return (
    <Select {...held.select} disabled={disabled}>
      <SelectTrigger className={className} {...trigger} {...held.trigger}>
        <SelectValue />
      </SelectTrigger>
      <SelectContent>
        {Object.keys(LABEL_COLORS).map((c) => (
          <SelectItem key={c} value={c}>
            <span aria-hidden className={cn("inline-block size-3 shrink-0 rounded-[3px]", LABEL_COLORS[c])} />
            {colourName(c)}
          </SelectItem>
        ))}
      </SelectContent>
    </Select>
  );
}

export function LabelsSettings() {
  const { project } = useProject();
  const queryClient = useQueryClient();
  const confirm = useConfirm();
  const labels = useLabels(project.key);
  const refresh = () => {
    void queryClient.invalidateQueries({ queryKey: ["project", project.key, "labels"] });
    void queryClient.invalidateQueries({ queryKey: ["issues"] });
  };
  const [name, setName] = useState("");
  const [color, setColor] = useState("blue");
  const create = useMutation({
    mutationFn: () => apiPost(`/projects/${project.key}/labels`, { name, color }),
    onSuccess: () => {
      setName("");
      refresh();
      notify.success("Label added.");
    },
  });
  const update = useMutation({
    mutationFn: ({ id, changes }: { id: string; changes: Record<string, string> }) => apiPatch(`/projects/${project.key}/labels/${id}`, changes),
    onSuccess: refresh,
  });
  const remove = useMutation({
    mutationFn: (id: string) => apiDelete(`/projects/${project.key}/labels/${id}`),
    onSuccess: refresh,
  });
  const error = create.error ?? update.error ?? remove.error;
  const disabled = project.is_archived;

  return (
    <SettingsSection title="Labels" description="Labels group items across statuses, for example by channel or customer.">
      {error ? <Alert variant="destructive">{errorText(error)}</Alert> : null}
      {labels.isPending ? (
        <SettingsListSkeleton label="Loading the labels" />
      ) : labels.error ? (
        <ErrorState error={labels.error} onRetry={() => void labels.refetch()} />
      ) : labels.data.length ? (
        <SettingsList aria-label="Labels">
          {labels.data.map((label) => (
            <li key={label.id} className="flex flex-wrap items-center gap-2 px-3 py-2">
              <Input
                aria-label={`Name of label ${label.name}`}
                defaultValue={label.name}
                key={label.name}
                className="min-w-36 flex-1 sm:max-w-52"
                disabled={disabled}
                onBlur={(e) => {
                  const value = e.target.value.trim();
                  if (value && value !== label.name) update.mutate({ id: label.id, changes: { name: value } }, { onSuccess: () => notify.success("Label renamed.") });
                }}
              />
              <ColourSelect
                aria-label={`Colour of ${label.name}`}
                className="w-32"
                value={label.color}
                disabled={disabled}
                onValueChange={(next) => update.mutate({ id: label.id, changes: { color: next } }, { onSuccess: () => notify.success("Colour saved.") })}
              />
              <span className="flex items-center gap-2 text-sm whitespace-nowrap text-muted-foreground">
                <LabelChip label={label} />
                {items(label.issue_count)}
              </span>
              <Button
                size="sm"
                variant="ghost"
                className="ml-auto text-destructive hover:text-destructive"
                aria-label={`Delete the label ${label.name}`}
                disabled={disabled || remove.isPending}
                onClick={async () => {
                  const ok = await confirm({
                    title: `Delete the label “${label.name}”?`,
                    description: `It is taken off ${items(label.issue_count)}. The items themselves stay. This cannot be undone.`,
                    confirmLabel: "Delete",
                    destructive: true,
                  });
                  if (ok) remove.mutate(label.id, { onSuccess: () => notify.success("Label deleted.") });
                }}
              >
                <Trash2Icon aria-hidden />
                Delete
              </Button>
            </li>
          ))}
        </SettingsList>
      ) : (
        <EmptyState compact headingLevel="h3" title="No labels yet">
          Add one below, for example “Website” or the name of a customer.
        </EmptyState>
      )}
      <form
        className="border-t pt-4"
        onSubmit={(e) => {
          e.preventDefault();
          create.mutate();
        }}
      >
        <FormSection title="Add a label">
          <div className="grid gap-4 sm:grid-cols-[minmax(0,1fr)_11rem]">
            <Field label="New label">
              {(props) => <Input {...props} value={name} onChange={(e) => setName(e.target.value)} placeholder="For example: Website" disabled={disabled} required />}
            </Field>
            <Field label="Colour">
              {(props) => <ColourSelect {...props} value={color} onValueChange={setColor} disabled={disabled} />}
            </Field>
          </div>
          <div>
            <Button type="submit" disabled={disabled || create.isPending}>
              <PlusIcon aria-hidden />
              {create.isPending ? "Adding…" : "Add label"}
            </Button>
          </div>
        </FormSection>
      </form>
    </SettingsSection>
  );
}
