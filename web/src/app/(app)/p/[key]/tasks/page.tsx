"use client";

/** The project as a tree: phases, their task lists, tasks and sub-tasks, with progress rolled up. */
import { useMutation, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";

import { IssueLink, Person, PriorityIcon, RepeatIcon, StatusBadge, TypeIcon } from "@/components/issue/bits";
import { EmptyState, ErrorState, Loading } from "@/components/page";
import { useProject } from "@/components/project/context";
import { activePeople, useMembers } from "@/components/project/data";
import { Progress, dateRange, hours, useOutline } from "@/components/project/planning";
import { Alert } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { Dialog } from "@/components/ui/dialog";
import { Field, Input, Select } from "@/components/ui/input";
import { apiDelete, apiPatch, apiPost, errorText, fieldErrors } from "@/lib/api";
import { confirmThen } from "@/lib/confirm";
import { refreshProgress } from "@/lib/progress";
import { formatDueDate } from "@/lib/format";
import { isOverdue } from "@/lib/issues";
import type { Issue, Outline, Phase, TaskList } from "@/lib/types";
import { cn } from "@/lib/utils";

type Editing =
  | { kind: "phase"; phase?: Phase }
  | { kind: "list"; list?: TaskList; phaseId?: string | null }
  | null;

export default function TasksPage() {
  const { project, canWrite, isAdmin } = useProject();
  const queryClient = useQueryClient();
  const outline = useOutline(project.key);
  const [editing, setEditing] = useState<Editing>(null);
  const [hideDone, setHideDone] = useState(false);
  const [closed, setClosed] = useState<Set<string>>(new Set());
  const refresh = () => {
    refreshProgress(queryClient, project.key);
    void queryClient.invalidateQueries({ queryKey: ["issues"] });
  };
  const removePhase = useMutation({
    mutationFn: (id: string) => apiDelete(`/projects/${project.key}/phases/${id}`),
    onSuccess: refresh,
  });
  const removeList = useMutation({
    mutationFn: (id: string) => apiDelete(`/projects/${project.key}/task-lists/${id}`),
    onSuccess: refresh,
  });

  if (outline.isPending) return <Loading />;
  if (outline.error) return <ErrorState error={outline.error} />;
  const data = outline.data;
  const canManage = isAdmin && !project.is_archived;
  const total = data.project.rollup;
  const loose = data.task_lists.filter((l) => !l.phase_id);
  const unlisted = data.tasks.filter((t) => !t.task_list && !t.parent_task && t.type !== "epic");
  const toggle = (id: string) =>
    setClosed((prev) => {
      const next = new Set(prev);
      if (next.has(id)) next.delete(id);
      else next.add(id);
      return next;
    });
  const error = removePhase.error ?? removeList.error;

  return (
    <div className="flex flex-col gap-4">
      <div className="flex flex-wrap items-center gap-x-6 gap-y-2 rounded-lg border bg-card p-4 text-sm">
        <span className="flex items-center gap-2 font-medium">
          Whole project <Progress percent={total.percent_complete} />
        </span>
        <span>
          {total.done_count} of {total.task_count} tasks done
        </span>
        <span>
          {hours(total.logged_hours)} logged of {hours(total.estimate_hours)} planned
        </span>
        <span className="text-muted-foreground">{dateRange(data.project.start_date ?? total.start_date, data.project.end_date ?? total.end_date)}</span>
        <span className="ml-auto flex flex-wrap items-center gap-2">
          <label className="flex items-center gap-2">
            <input type="checkbox" checked={hideDone} onChange={(e) => setHideDone(e.target.checked)} /> Hide done
          </label>
          {canWrite ? (
            <Button size="sm" variant="outline" onClick={() => setEditing({ kind: "list", phaseId: null })}>
              New task list
            </Button>
          ) : null}
          {canManage ? (
            <Button size="sm" onClick={() => setEditing({ kind: "phase" })}>
              New phase
            </Button>
          ) : null}
        </span>
      </div>
      {error ? <Alert tone="danger">{errorText(error)}</Alert> : null}
      {data.truncated ? <Alert tone="warn">This project is large: the first 500 tasks are shown.</Alert> : null}
      {data.phases.length === 0 && data.task_lists.length === 0 ? (
        <EmptyState title="No phases or task lists yet">
          A phase is a stage of the project, such as Design or Launch. Each phase holds task lists, and each list holds
          tasks. {canManage ? "Start with New phase." : "A project admin can add them."}
        </EmptyState>
      ) : null}
      {data.phases.map((phase) => (
        <section key={phase.id} aria-label={phase.name} className="overflow-hidden rounded-lg border bg-card">
          <header className="flex flex-wrap items-center gap-x-4 gap-y-1 bg-muted/60 px-3 py-2">
            <button type="button" className="flex items-center gap-2 text-left font-semibold" aria-expanded={!closed.has(phase.id)} onClick={() => toggle(phase.id)}>
              <span aria-hidden>{closed.has(phase.id) ? "▸" : "▾"}</span>
              {phase.name}
            </button>
            <Progress percent={phase.rollup.percent_complete} />
            <span className="text-sm text-muted-foreground">
              {phase.rollup.done_count}/{phase.rollup.task_count} tasks · {dateRange(phase.start_date, phase.end_date)}
              {phase.owner ? ` · ${phase.owner.display_name}` : ""}
            </span>
            <span className="ml-auto flex gap-1">
              {canWrite ? (
                <Button size="sm" variant="ghost" onClick={() => setEditing({ kind: "list", phaseId: phase.id })}>
                  Add task list
                </Button>
              ) : null}
              {canManage ? (
                <>
                  <Button size="sm" variant="ghost" onClick={() => setEditing({ kind: "phase", phase })}>
                    Edit
                  </Button>
                  <Button size="sm" variant="ghost" disabled={removePhase.isPending} onClick={() => confirmThen(`Delete the phase “${phase.name}”?`, () => removePhase.mutate(phase.id))}>
                    Delete
                  </Button>
                </>
              ) : null}
            </span>
          </header>
          {closed.has(phase.id) ? null : (
            <div className="flex flex-col">
              {data.task_lists
                .filter((l) => l.phase_id === phase.id)
                .map((list) => (
                  <ListBlock
                    key={list.id}
                    list={list}
                    data={data}
                    hideDone={hideDone}
                    onEdit={() => setEditing({ kind: "list", list })}
                    onDelete={canManage ? () => confirmThen(`Delete the task list “${list.name}”?`, () => removeList.mutate(list.id)) : undefined}
                    onChanged={refresh}
                  />
                ))}
              {data.task_lists.every((l) => l.phase_id !== phase.id) ? (
                <p className="px-3 py-3 text-sm text-muted-foreground">No task lists in this phase yet.</p>
              ) : null}
            </div>
          )}
        </section>
      ))}
      {loose.length ? (
        <section aria-label="Task lists outside a phase" className="overflow-hidden rounded-lg border bg-card">
          <header className="bg-muted/60 px-3 py-2 font-semibold">Not in a phase</header>
          {loose.map((list) => (
            <ListBlock
              key={list.id}
              list={list}
              data={data}
              hideDone={hideDone}
              onEdit={() => setEditing({ kind: "list", list })}
              onDelete={canManage ? () => confirmThen(`Delete the task list “${list.name}”?`, () => removeList.mutate(list.id)) : undefined}
              onChanged={refresh}
            />
          ))}
        </section>
      ) : null}
      {unlisted.length ? (
        <section aria-label="Tasks outside a list" className="overflow-hidden rounded-lg border bg-card">
          <header className="bg-muted/60 px-3 py-2 font-semibold">
            Not in a task list <span className="text-sm font-normal text-muted-foreground">({unlisted.length})</span>
          </header>
          <TaskRows tasks={unlisted} all={data.tasks} hideDone={hideDone} />
        </section>
      ) : null}
      {editing?.kind === "phase" ? <PhaseDialog phase={editing.phase} onClose={() => setEditing(null)} onDone={refresh} /> : null}
      {editing?.kind === "list" ? (
        <ListDialog list={editing.list} phaseId={editing.phaseId ?? editing.list?.phase_id ?? null} phases={data.phases} onClose={() => setEditing(null)} onDone={refresh} />
      ) : null}
    </div>
  );
}

function ListBlock({
  list,
  data,
  hideDone,
  onEdit,
  onDelete,
  onChanged,
}: {
  list: TaskList;
  data: Outline;
  hideDone: boolean;
  onEdit: () => void;
  onDelete?: () => void;
  onChanged: () => void;
}) {
  const { project, canWrite } = useProject();
  const [title, setTitle] = useState("");
  const add = useMutation({
    mutationFn: () => apiPost(`/projects/${project.key}/issues`, { title, task_list_id: list.id }),
    onSuccess: () => {
      setTitle("");
      onChanged();
    },
  });
  const tasks = data.tasks.filter((t) => t.task_list?.id === list.id && !t.parent_task);
  return (
    <div className="border-t">
      <div className="flex flex-wrap items-center gap-x-4 gap-y-1 px-3 py-2">
        <h3 className="font-medium">{list.name}</h3>
        <Progress percent={list.rollup.percent_complete} />
        <span className="text-sm text-muted-foreground">
          {list.rollup.done_count}/{list.rollup.task_count} tasks · {hours(list.rollup.logged_hours)} of {hours(list.rollup.estimate_hours)}
        </span>
        {canWrite ? (
          <span className="ml-auto flex gap-1">
            <Button size="sm" variant="ghost" onClick={onEdit}>
              Edit
            </Button>
            {onDelete ? (
              <Button size="sm" variant="ghost" onClick={onDelete}>
                Delete
              </Button>
            ) : null}
          </span>
        ) : null}
      </div>
      <TaskRows tasks={tasks} all={data.tasks} hideDone={hideDone} />
      {canWrite ? (
        <form
          className="flex items-center gap-2 border-t px-3 py-2"
          onSubmit={(e) => {
            e.preventDefault();
            if (title.trim()) add.mutate();
          }}
        >
          <Input aria-label={`New task in ${list.name}`} placeholder="Add a task and press Enter" value={title} maxLength={255} onChange={(e) => setTitle(e.target.value)} className="h-9" />
          <Button type="submit" size="sm" variant="outline" disabled={add.isPending || !title.trim()}>
            Add task
          </Button>
          {add.error ? <span className="text-sm text-danger">{errorText(add.error)}</span> : null}
        </form>
      ) : null}
    </div>
  );
}

function TaskRows({ tasks, all, hideDone }: { tasks: Issue[]; all: Issue[]; hideDone: boolean }) {
  const shown = hideDone ? tasks.filter((t) => t.status.category !== "done") : tasks;
  if (!shown.length) return <p className="px-3 py-2 text-sm text-muted-foreground">{tasks.length ? "Everything here is done." : "No tasks yet."}</p>;
  return (
    <ul className="flex flex-col divide-y border-t text-sm">
      {shown.map((task) => {
        const subs = all.filter((t) => t.parent_task?.id === task.id && (!hideDone || t.status.category !== "done"));
        return (
          <li key={task.id}>
            <TaskRow task={task} />
            {subs.length ? (
              <ul className="flex flex-col divide-y border-t bg-muted/20">
                {subs.map((sub) => (
                  <li key={sub.id}>
                    <TaskRow task={sub} sub />
                  </li>
                ))}
              </ul>
            ) : null}
          </li>
        );
      })}
    </ul>
  );
}

function TaskRow({ task, sub = false }: { task: Issue; sub?: boolean }) {
  const overdue = isOverdue(task.due_date, task.status.category);
  return (
    <div className={cn("grid grid-cols-[minmax(0,1fr)_auto] items-center gap-x-3 gap-y-1 px-3 py-2 lg:grid-cols-[minmax(0,1fr)_8rem_10rem_11rem_7rem_9.5rem]", sub && "pl-10")}>
      <span className="flex min-w-0 items-center gap-2">
        <TypeIcon type={task.type} />
        <IssueLink issueKey={task.key} className="font-mono text-xs text-muted-foreground" />
        <IssueLink issueKey={task.key} className={cn("min-w-0 truncate font-medium", task.status.category === "done" && "text-muted-foreground line-through")}>
          {task.title}
        </IssueLink>
        <RepeatIcon recurrence={task.recurrence} />
        <PriorityIcon priority={task.priority} />
      </span>
      <span>
        <StatusBadge status={task.status} />
      </span>
      <span className="hidden truncate lg:block">
        <Person person={task.assignee} />
      </span>
      <span className={cn("hidden whitespace-nowrap text-muted-foreground lg:block", overdue && "font-medium text-danger")}>
        {task.start_date || task.due_date
          ? `${task.start_date ? formatDueDate(task.start_date, false) : "…"} – ${task.due_date ? formatDueDate(task.due_date, false) : "…"}`
          : "No dates"}
      </span>
      <span className="hidden whitespace-nowrap text-right tabular-nums text-muted-foreground lg:block" title="Logged of planned hours">
        {task.logged_hours ? hours(task.logged_hours) : "0 h"} / {hours(task.estimate_hours)}
      </span>
      <span className="hidden lg:block">
        <Progress percent={task.percent_complete} />
      </span>
    </div>
  );
}

function PhaseDialog({ phase, onClose, onDone }: { phase?: Phase; onClose: () => void; onDone: () => void }) {
  const { project } = useProject();
  const members = useMembers(project.key);
  const [form, setForm] = useState({
    name: phase?.name ?? "",
    owner_id: phase?.owner?.id ?? "",
    start_date: phase?.start_date ?? "",
    end_date: phase?.end_date ?? "",
  });
  const save = useMutation({
    mutationFn: () => {
      const body = { name: form.name, owner_id: form.owner_id || null, start_date: form.start_date || null, end_date: form.end_date || null };
      return phase ? apiPatch(`/projects/${project.key}/phases/${phase.id}`, body) : apiPost(`/projects/${project.key}/phases`, body);
    },
    onSuccess: () => {
      onDone();
      onClose();
    },
  });
  const errors = fieldErrors(save.error);
  return (
    <Dialog open onClose={onClose} title={phase ? "Edit phase" : "New phase"} description="A phase is a stage of the project with its own dates and owner.">
      <form
        className="flex flex-col gap-3"
        onSubmit={(e) => {
          e.preventDefault();
          save.mutate();
        }}
      >
        <Field label="Name" error={errors.name}>
          {(p) => <Input {...p} value={form.name} maxLength={120} onChange={(e) => setForm({ ...form, name: e.target.value })} required autoFocus />}
        </Field>
        <Field label="Owner" error={errors.owner_id}>
          {(p) => (
            <Select {...p} value={form.owner_id} onChange={(e) => setForm({ ...form, owner_id: e.target.value })}>
              <option value="">No owner</option>
              {activePeople(members.data).map((person) => (
                <option key={person.id} value={person.id}>
                  {person.display_name}
                </option>
              ))}
            </Select>
          )}
        </Field>
        <div className="grid grid-cols-2 gap-3">
          <Field label="Start">{(p) => <Input {...p} type="date" value={form.start_date} onChange={(e) => setForm({ ...form, start_date: e.target.value })} />}</Field>
          <Field label="End" error={errors.end_date}>
            {(p) => <Input {...p} type="date" value={form.end_date} onChange={(e) => setForm({ ...form, end_date: e.target.value })} />}
          </Field>
        </div>
        {save.error && !Object.keys(errors).length ? <Alert tone="danger">{errorText(save.error)}</Alert> : null}
        <div className="flex justify-end gap-2">
          <Button variant="ghost" onClick={onClose}>
            Cancel
          </Button>
          <Button type="submit" disabled={save.isPending}>
            {phase ? "Save" : "Create phase"}
          </Button>
        </div>
      </form>
    </Dialog>
  );
}

function ListDialog({
  list,
  phaseId,
  phases,
  onClose,
  onDone,
}: {
  list?: TaskList;
  phaseId: string | null;
  phases: Phase[];
  onClose: () => void;
  onDone: () => void;
}) {
  const { project } = useProject();
  const [name, setName] = useState(list?.name ?? "");
  const [phase, setPhase] = useState(phaseId ?? "");
  const save = useMutation({
    mutationFn: () => {
      const body = { name, phase_id: phase || null };
      return list ? apiPatch(`/projects/${project.key}/task-lists/${list.id}`, body) : apiPost(`/projects/${project.key}/task-lists`, body);
    },
    onSuccess: () => {
      onDone();
      onClose();
    },
  });
  const errors = fieldErrors(save.error);
  return (
    <Dialog open onClose={onClose} title={list ? "Edit task list" : "New task list"} description="A task list groups related tasks inside a phase.">
      <form
        className="flex flex-col gap-3"
        onSubmit={(e) => {
          e.preventDefault();
          save.mutate();
        }}
      >
        <Field label="Name" error={errors.name}>
          {(p) => <Input {...p} value={name} maxLength={120} onChange={(e) => setName(e.target.value)} required autoFocus />}
        </Field>
        <Field label="Phase" error={errors.phase_id}>
          {(p) => (
            <Select {...p} value={phase} onChange={(e) => setPhase(e.target.value)}>
              <option value="">No phase</option>
              {phases.map((item) => (
                <option key={item.id} value={item.id}>
                  {item.name}
                </option>
              ))}
            </Select>
          )}
        </Field>
        {save.error && !Object.keys(errors).length ? <Alert tone="danger">{errorText(save.error)}</Alert> : null}
        <div className="flex justify-end gap-2">
          <Button variant="ghost" onClick={onClose}>
            Cancel
          </Button>
          <Button type="submit" disabled={save.isPending}>
            {list ? "Save" : "Create task list"}
          </Button>
        </div>
      </form>
    </Dialog>
  );
}
