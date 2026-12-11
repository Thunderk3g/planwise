"use client";

import { useMutation, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";

import { LabelChip } from "@/components/issue/bits";
import { ErrorState, Loading } from "@/components/page";
import { useProject } from "@/components/project/context";
import { useLabels, useStatuses } from "@/components/project/data";
import { Alert } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import { Modal } from "@/components/modal";
import { Field } from "@/components/form";
import { Input } from "@/components/ui/input";
import { NativeSelect } from "@/components/ui/native-select";
import { apiDelete, apiPatch, apiPost, apiPut, errorText } from "@/lib/api";
import { CATEGORY_LABEL, LABEL_COLORS } from "@/lib/issues";
import type { Category, Status } from "@/lib/types";

const CATEGORIES: Category[] = ["todo", "in_progress", "done"];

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

  if (statuses.isPending) return <Loading />;
  if (statuses.error) return <ErrorState error={statuses.error} />;
  const list = statuses.data;
  const move = (index: number, delta: number) => {
    const ids = list.map((s) => s.id);
    const [item] = ids.splice(index, 1);
    ids.splice(index + delta, 0, item);
    reorder.mutate(ids);
  };

  return (
    <Card>
      <CardHeader>
        <CardTitle>Statuses</CardTitle>
        <p className="text-sm text-muted-foreground">
          The columns of the board, left to right. Each belongs to a category: To Do, In Progress or Done. A project
          always keeps at least one To Do and one Done status.
        </p>
      </CardHeader>
      <CardContent className="flex flex-col gap-4">
        {error ? <Alert variant="destructive">{errorText(error)}</Alert> : null}
        <ul className="flex flex-col divide-y rounded-md border">
          {list.map((status, index) => (
            <li key={status.id} className="flex flex-wrap items-center gap-2 px-3 py-2">
              <Input
                aria-label={`Name of ${status.name}`}
                defaultValue={status.name}
                key={status.name}
                className="h-9 w-44"
                disabled={disabled}
                onBlur={(e) => {
                  const value = e.target.value.trim();
                  if (value && value !== status.name) update.mutate({ id: status.id, changes: { name: value } });
                }}
              />
              <NativeSelect
                aria-label={`Category of ${status.name}`}
                wrapperClassName="h-9 w-40"
                value={status.category}
                disabled={disabled}
                onChange={(e) => update.mutate({ id: status.id, changes: { category: e.target.value as Category } })}
              >
                {CATEGORIES.map((c) => (
                  <option key={c} value={c}>
                    {CATEGORY_LABEL[c]}
                  </option>
                ))}
              </NativeSelect>
              <span className="text-sm text-muted-foreground">{status.issue_count ?? 0} items</span>
              <span className="ml-auto flex gap-1">
                <Button size="sm" variant="ghost" aria-label={`Move ${status.name} left`} disabled={disabled || index === 0} onClick={() => move(index, -1)}>
                  ↑
                </Button>
                <Button size="sm" variant="ghost" aria-label={`Move ${status.name} right`} disabled={disabled || index === list.length - 1} onClick={() => move(index, 1)}>
                  ↓
                </Button>
                <Button size="sm" variant="ghost" disabled={disabled} onClick={() => setDeleting(status)}>
                  Delete
                </Button>
              </span>
            </li>
          ))}
        </ul>
        <form
          className="flex flex-wrap items-end gap-2"
          onSubmit={(e) => {
            e.preventDefault();
            create.mutate();
          }}
        >
          <Field label="New status">
            {(props) => <Input {...props} value={name} onChange={(e) => setName(e.target.value)} placeholder="For example: Review" disabled={disabled} required />}
          </Field>
          <Field label="Category">
            {(props) => (
              <NativeSelect {...props} value={category} onChange={(e) => setCategory(e.target.value as Category)} disabled={disabled}>
                {CATEGORIES.map((c) => (
                  <option key={c} value={c}>
                    {CATEGORY_LABEL[c]}
                  </option>
                ))}
              </NativeSelect>
            )}
          </Field>
          <Button type="submit" disabled={disabled || create.isPending}>
            Add status
          </Button>
        </form>
      </CardContent>
      {deleting ? <DeleteStatus status={deleting} others={list.filter((s) => s.id !== deleting.id)} onClose={() => setDeleting(null)} onDone={refresh} /> : null}
    </Card>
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
    },
  });
  return (
    <Modal open onClose={onClose} title={`Delete “${status.name}”?`}>
      {used ? (
        <Field label={`Move its ${status.issue_count} items to`}>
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
      ) : (
        <p className="text-sm">No items use this status.</p>
      )}
      {remove.error ? <Alert variant="destructive">{errorText(remove.error)}</Alert> : null}
      <div className="flex justify-end gap-2">
        <Button variant="ghost" onClick={onClose}>
          Cancel
        </Button>
        <Button variant="destructive" disabled={remove.isPending} onClick={() => remove.mutate()}>
          Delete status
        </Button>
      </div>
    </Modal>
  );
}

export function LabelsSettings() {
  const { project } = useProject();
  const queryClient = useQueryClient();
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
  const colors = Object.keys(LABEL_COLORS);

  return (
    <Card>
      <CardHeader>
        <CardTitle>Labels</CardTitle>
        <p className="text-sm text-muted-foreground">Labels group items across statuses, for example by channel or customer.</p>
      </CardHeader>
      <CardContent className="flex flex-col gap-4">
        {error ? <Alert variant="destructive">{errorText(error)}</Alert> : null}
        {labels.isPending ? (
          <Loading />
        ) : labels.error ? (
          <ErrorState error={labels.error} />
        ) : labels.data.length ? (
          <ul className="flex flex-col divide-y rounded-md border">
            {labels.data.map((label) => (
              <li key={label.id} className="flex flex-wrap items-center gap-2 px-3 py-2">
                <LabelChip label={label} />
                <Input
                  aria-label={`Name of label ${label.name}`}
                  defaultValue={label.name}
                  key={label.name}
                  className="h-9 w-44"
                  disabled={disabled}
                  onBlur={(e) => {
                    const value = e.target.value.trim();
                    if (value && value !== label.name) update.mutate({ id: label.id, changes: { name: value } });
                  }}
                />
                <NativeSelect aria-label={`Colour of ${label.name}`} wrapperClassName="h-9 w-32" value={label.color} disabled={disabled} onChange={(e) => update.mutate({ id: label.id, changes: { color: e.target.value } })}>
                  {colors.map((c) => (
                    <option key={c} value={c}>
                      {c}
                    </option>
                  ))}
                </NativeSelect>
                <span className="text-sm text-muted-foreground">{label.issue_count ?? 0} items</span>
                <Button size="sm" variant="ghost" className="ml-auto" disabled={disabled} onClick={() => remove.mutate(label.id)}>
                  Delete
                </Button>
              </li>
            ))}
          </ul>
        ) : (
          <p className="text-sm text-muted-foreground">No labels yet.</p>
        )}
        <form
          className="flex flex-wrap items-end gap-2"
          onSubmit={(e) => {
            e.preventDefault();
            create.mutate();
          }}
        >
          <Field label="New label">
            {(props) => <Input {...props} value={name} onChange={(e) => setName(e.target.value)} disabled={disabled} required />}
          </Field>
          <Field label="Colour">
            {(props) => (
              <NativeSelect {...props} value={color} onChange={(e) => setColor(e.target.value)} disabled={disabled}>
                {colors.map((c) => (
                  <option key={c} value={c}>
                    {c}
                  </option>
                ))}
              </NativeSelect>
            )}
          </Field>
          <Button type="submit" disabled={disabled || create.isPending}>
            Add label
          </Button>
        </form>
      </CardContent>
    </Card>
  );
}
