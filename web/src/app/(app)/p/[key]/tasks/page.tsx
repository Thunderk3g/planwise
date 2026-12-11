"use client";

/** The project as a tree: phases, their task lists, tasks and sub-tasks, with progress rolled up. */
import { useMutation, useQueryClient } from "@tanstack/react-query";
import { ChevronRightIcon, ListTreeIcon, PencilIcon, PlusIcon, Trash2Icon } from "lucide-react";
import { useState } from "react";

import { useConfirm } from "@/components/confirm-dialog";
import { RowActions } from "@/components/data-table";
import { Field, FormActions, SwitchField } from "@/components/form";
import { IssueLink, Person, PriorityIcon, RepeatIcon, StatusBadge, TypeIcon } from "@/components/issue/bits";
import { Modal } from "@/components/modal";
import { CardSkeleton, EmptyState, ErrorState } from "@/components/page";
import { useProject } from "@/components/project/context";
import { activePeople, useMembers } from "@/components/project/data";
import { Progress, dateRange, hours, useOutline } from "@/components/project/planning";
import { Alert } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { Collapsible, CollapsibleContent, CollapsibleTrigger } from "@/components/ui/collapsible";
import { Input } from "@/components/ui/input";
import { NativeSelect } from "@/components/ui/native-select";
import { Skeleton } from "@/components/ui/skeleton";
import { apiDelete, apiPatch, apiPost, errorText, fieldErrors } from "@/lib/api";
import { notify } from "@/lib/notify";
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
  const confirm = useConfirm();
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
    onSuccess: () => {
      refresh();
      notify.success("Phase deleted.");
    },
  });
  const removeList = useMutation({
    mutationFn: (id: string) => apiDelete(`/projects/${project.key}/task-lists/${id}`),
    onSuccess: () => {
      refresh();
      notify.success("Task list deleted.");
    },
  });

  if (outline.isPending) {
    return (
      <div role="status" aria-busy="true" className="flex flex-col gap-4">
        <span className="sr-only">Loading the tasks</span>
        <Skeleton className="h-16 w-full rounded-lg" />
        <CardSkeleton lines={4} />
        <CardSkeleton lines={3} />
      </div>
    );
  }
  if (outline.error) return <ErrorState error={outline.error} onRetry={() => void outline.refetch()} />;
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
  const deletePhase = async (phase: Phase) => {
    const ok = await confirm({
      title: `Delete the phase “${phase.name}”?`,
      description: "Its task lists and their tasks are kept: the lists move to “Not in a phase”. This cannot be undone.",
      confirmLabel: "Delete phase",
      destructive: true,
    });
    if (ok) removePhase.mutate(phase.id);
  };
  const deleteList = async (list: TaskList) => {
    const ok = await confirm({
      title: `Delete the task list “${list.name}”?`,
      description: "Its tasks are kept: they move to “Not in a task list”. This cannot be undone.",
      confirmLabel: "Delete task list",
      destructive: true,
    });
    if (ok) removeList.mutate(list.id);
  };

  return (
    <div className="@container flex min-w-0 flex-col gap-4">
      <div className="flex flex-wrap items-center justify-between gap-x-4 gap-y-2">
        <SwitchField label="Hide done" checked={hideDone} onCheckedChange={setHideDone} className="items-center" />
        {canWrite || canManage ? (
          <div className="flex flex-wrap items-center gap-2">
            {canWrite ? (
              <Button variant="outline" onClick={() => setEditing({ kind: "list", phaseId: null })}>
                <PlusIcon aria-hidden />
                New task list
              </Button>
            ) : null}
            {canManage ? (
              <Button onClick={() => setEditing({ kind: "phase" })}>
                <PlusIcon aria-hidden />
                New phase
              </Button>
            ) : null}
          </div>
        ) : null}
      </div>
      <div className="flex flex-wrap items-center gap-x-6 gap-y-1 rounded-lg border bg-card px-4 py-3 text-sm shadow-xs">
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
      </div>
      {error ? <Alert variant="destructive">{errorText(error)}</Alert> : null}
      {data.truncated ? <Alert variant="warning">This project is large: the first 500 tasks are shown.</Alert> : null}
      {data.phases.length === 0 && data.task_lists.length === 0 ? (
        <EmptyState
          icon={<ListTreeIcon />}
          title="No phases or task lists yet"
          action={
            canManage ? (
              <Button onClick={() => setEditing({ kind: "phase" })}>
                <PlusIcon aria-hidden />
                Add the first phase
              </Button>
            ) : canWrite ? (
              <Button variant="outline" onClick={() => setEditing({ kind: "list", phaseId: null })}>
                <PlusIcon aria-hidden />
                Add a task list
              </Button>
            ) : null
          }
        >
          A phase is a stage of the project, such as Design or Launch. Each phase holds task lists, and each list holds
          tasks. {canManage ? "Start with a phase." : "A project admin can add phases."}
        </EmptyState>
      ) : null}
      {data.phases.map((phase) => (
        <Collapsible key={phase.id} asChild open={!closed.has(phase.id)} onOpenChange={() => toggle(phase.id)}>
          <section aria-label={phase.name} className="overflow-hidden rounded-lg border bg-card shadow-xs">
            <header className="flex flex-wrap items-center gap-x-4 gap-y-1 bg-muted/60 py-1.5 pr-2 pl-3">
              <h2 className="min-w-0 text-base leading-snug font-semibold">
                <CollapsibleTrigger className="group/phase flex min-h-8 items-center gap-1.5 rounded-sm text-left outline-none focus-visible:ring-[3px] focus-visible:ring-ring/50">
                  <ChevronRightIcon aria-hidden className="size-4 shrink-0 text-muted-foreground transition-transform group-data-[state=open]/phase:rotate-90" />
                  <span className="min-w-0 break-words">{phase.name}</span>
                </CollapsibleTrigger>
              </h2>
              <Progress percent={phase.rollup.percent_complete} />
              <span className="text-sm text-muted-foreground">
                {phase.rollup.done_count}/{phase.rollup.task_count} tasks · {dateRange(phase.start_date, phase.end_date)}
                {phase.owner ? ` · ${phase.owner.display_name}` : ""}
              </span>
              <span className="ml-auto flex items-center gap-1">
                {canWrite ? (
                  <Button size="sm" variant="ghost" onClick={() => setEditing({ kind: "list", phaseId: phase.id })}>
                    <PlusIcon aria-hidden />
                    Add task list
                  </Button>
                ) : null}
                {canManage ? (
                  <RowActions
                    label={`Actions for the phase ${phase.name}`}
                    actions={[
                      { label: "Edit phase", icon: <PencilIcon aria-hidden />, onSelect: () => setEditing({ kind: "phase", phase }) },
                      { label: "Delete phase", icon: <Trash2Icon aria-hidden />, destructive: true, disabled: removePhase.isPending, onSelect: () => void deletePhase(phase) },
                    ]}
                  />
                ) : null}
              </span>
            </header>
            <CollapsibleContent className="flex flex-col">
              {data.task_lists
                .filter((l) => l.phase_id === phase.id)
                .map((list) => (
                  <ListBlock
                    key={list.id}
                    list={list}
                    data={data}
                    hideDone={hideDone}
                    onEdit={() => setEditing({ kind: "list", list })}
                    onDelete={canManage ? () => void deleteList(list) : undefined}
                    onChanged={refresh}
                  />
                ))}
              {data.task_lists.every((l) => l.phase_id !== phase.id) ? (
                <p className="border-t px-3 py-3 text-sm text-muted-foreground">
                  No task lists in this phase yet.{canWrite ? " Use “Add task list” to start one." : ""}
                </p>
              ) : null}
            </CollapsibleContent>
          </section>
        </Collapsible>
      ))}
      {loose.length ? (
        <section aria-label="Task lists outside a phase" className="overflow-hidden rounded-lg border bg-card shadow-xs">
          <header className="bg-muted/60 px-3 py-2.5">
            <h2 className="text-base leading-snug font-semibold">Not in a phase</h2>
          </header>
          {loose.map((list) => (
            <ListBlock
              key={list.id}
              list={list}
              data={data}
              hideDone={hideDone}
              onEdit={() => setEditing({ kind: "list", list })}
              onDelete={canManage ? () => void deleteList(list) : undefined}
              onChanged={refresh}
            />
          ))}
        </section>
      ) : null}
      {unlisted.length ? (
        <section aria-label="Tasks outside a list" className="overflow-hidden rounded-lg border bg-card shadow-xs">
          <header className="bg-muted/60 px-3 py-2.5">
            <h2 className="text-base leading-snug font-semibold">
              Not in a task list <span className="text-sm font-normal text-muted-foreground">({unlisted.length})</span>
            </h2>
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
      notify.success("Task added.", { id: "task-added" });
    },
  });
  const tasks = data.tasks.filter((t) => t.task_list?.id === list.id && !t.parent_task);
  return (
    <div className="border-t">
      <div className="flex flex-wrap items-center gap-x-4 gap-y-1 py-1.5 pr-2 pl-3">
        <h3 className="flex min-h-8 min-w-0 items-center font-medium break-words">{list.name}</h3>
        <Progress percent={list.rollup.percent_complete} />
        <span className="text-sm text-muted-foreground">
          {list.rollup.done_count}/{list.rollup.task_count} tasks · {hours(list.rollup.logged_hours)} of {hours(list.rollup.estimate_hours)}
        </span>
        {canWrite ? (
          <span className="ml-auto flex gap-1">
            {onDelete ? (
              <RowActions
                label={`Actions for the task list ${list.name}`}
                actions={[
                  { label: "Edit task list", icon: <PencilIcon aria-hidden />, onSelect: onEdit },
                  { label: "Delete task list", icon: <Trash2Icon aria-hidden />, destructive: true, onSelect: onDelete },
                ]}
              />
            ) : (
              <Button size="sm" variant="ghost" aria-label={`Edit the task list ${list.name}`} onClick={onEdit}>
                <PencilIcon aria-hidden />
                Edit
              </Button>
            )}
          </span>
        ) : null}
      </div>
      <TaskRows tasks={tasks} all={data.tasks} hideDone={hideDone} />
      {canWrite ? (
        <form
          className="flex flex-wrap items-center gap-2 border-t px-3 py-2"
          onSubmit={(e) => {
            e.preventDefault();
            if (title.trim()) add.mutate();
          }}
        >
          <Input aria-label={`New task in ${list.name}`} placeholder="Add a task and press Enter" value={title} maxLength={255} onChange={(e) => setTitle(e.target.value)} className="h-8 min-w-0 flex-1 basis-48" />
          <Button type="submit" size="sm" variant="outline" disabled={add.isPending || !title.trim()}>
            <PlusIcon aria-hidden />
            {add.isPending ? "Adding…" : "Add task"}
          </Button>
          {add.error ? (
            <p role="alert" className="w-full text-sm text-destructive">
              {errorText(add.error)}
            </p>
          ) : null}
        </form>
      ) : null}
    </div>
  );
}

// A task's row. Narrow: the title and the status. Wider (by the width of the list, not of
// the screen): the assignee and the dates too, then the hours and the progress bar.
const ROW = "grid grid-cols-[minmax(0,1fr)_auto] items-center gap-x-3 gap-y-1 px-3 @3xl:grid-cols-[minmax(0,1fr)_7.5rem_9.5rem_8.5rem] @5xl:grid-cols-[minmax(0,1fr)_7.5rem_9.5rem_8.5rem_7rem_9rem]";

function TaskRows({ tasks, all, hideDone }: { tasks: Issue[]; all: Issue[]; hideDone: boolean }) {
  const shown = hideDone ? tasks.filter((t) => t.status.category !== "done") : tasks;
  if (!shown.length) return <p className="border-t px-3 py-2.5 text-sm text-muted-foreground">{tasks.length ? "Everything here is done." : "No tasks yet."}</p>;
  return (
    <>
      {/* Headings for the eye only: each cell below says what it is on its own. */}
      <div aria-hidden className={cn(ROW, "hidden border-t bg-muted/30 py-1.5 text-xs font-medium text-muted-foreground @3xl:grid")}>
        <span>Task</span>
        <span>Status</span>
        <span>Assignee</span>
        <span>Start – due</span>
        <span className="hidden text-right @5xl:block">Logged / planned</span>
        <span className="hidden @5xl:block">Progress</span>
      </div>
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
    </>
  );
}

function TaskRow({ task, sub = false }: { task: Issue; sub?: boolean }) {
  const overdue = isOverdue(task.due_date, task.status.category);
  return (
    <div className={cn(ROW, "py-2", sub && "pl-10")}>
      <span className="flex min-w-0 items-center gap-2">
        <TypeIcon type={task.type} />
        <IssueLink issueKey={task.key} className="shrink-0 font-mono text-xs whitespace-nowrap text-muted-foreground" />
        <IssueLink issueKey={task.key} className={cn("line-clamp-2 min-w-0 font-medium break-words", task.status.category === "done" && "text-muted-foreground line-through")}>
          {task.title}
        </IssueLink>
        <RepeatIcon recurrence={task.recurrence} />
        <PriorityIcon priority={task.priority} />
      </span>
      <span>
        <StatusBadge status={task.status} />
      </span>
      <span className="hidden truncate @3xl:block">
        <Person person={task.assignee} />
      </span>
      <span className={cn("hidden whitespace-nowrap text-muted-foreground @3xl:block", overdue && "font-medium text-destructive")}>
        {overdue ? <span className="sr-only">Overdue: </span> : null}
        {task.start_date || task.due_date
          ? `${task.start_date ? formatDueDate(task.start_date, false) : "…"} – ${task.due_date ? formatDueDate(task.due_date, false) : "…"}`
          : "No dates"}
      </span>
      <span className="hidden text-right whitespace-nowrap text-muted-foreground tabular-nums @5xl:block" title="Hours logged of hours planned">
        <span className="sr-only">Hours logged of planned: </span>
        {task.logged_hours ? hours(task.logged_hours) : "0 h"} / {hours(task.estimate_hours)}
      </span>
      <span className="hidden @5xl:block">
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
      notify.success(phase ? "Phase saved." : "Phase created.");
    },
  });
  const errors = fieldErrors(save.error);
  return (
    <Modal open onClose={onClose} title={phase ? "Edit phase" : "New phase"} description="A phase is a stage of the project with its own dates and owner.">
      <form
        className="flex flex-col gap-4"
        onSubmit={(e) => {
          e.preventDefault();
          save.mutate();
        }}
      >
        <Field label="Name" hint="For example: Design, Build or Launch" error={errors.name}>
          {(p) => <Input {...p} value={form.name} maxLength={120} onChange={(e) => setForm({ ...form, name: e.target.value })} required autoFocus />}
        </Field>
        <Field label="Owner" optional hint="The person who answers for this phase." error={errors.owner_id}>
          {(p) => (
            <NativeSelect {...p} value={form.owner_id} onChange={(e) => setForm({ ...form, owner_id: e.target.value })}>
              <option value="">No owner</option>
              {activePeople(members.data).map((person) => (
                <option key={person.id} value={person.id}>
                  {person.display_name}
                </option>
              ))}
            </NativeSelect>
          )}
        </Field>
        <div className="grid gap-4 sm:grid-cols-2">
          <Field label="Start date" optional error={errors.start_date}>
            {(p) => <Input {...p} type="date" value={form.start_date} onChange={(e) => setForm({ ...form, start_date: e.target.value })} />}
          </Field>
          <Field label="End date" optional error={errors.end_date}>
            {(p) => <Input {...p} type="date" value={form.end_date} onChange={(e) => setForm({ ...form, end_date: e.target.value })} />}
          </Field>
        </div>
        {save.error && !Object.keys(errors).length ? <Alert variant="destructive">{errorText(save.error)}</Alert> : null}
        <FormActions>
          <Button variant="ghost" onClick={onClose}>
            Cancel
          </Button>
          <Button type="submit" disabled={save.isPending}>
            {save.isPending ? "Saving…" : phase ? "Save" : "Create phase"}
          </Button>
        </FormActions>
      </form>
    </Modal>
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
      notify.success(list ? "Task list saved." : "Task list created.");
    },
  });
  const errors = fieldErrors(save.error);
  return (
    <Modal open onClose={onClose} title={list ? "Edit task list" : "New task list"} description="A task list groups related tasks inside a phase.">
      <form
        className="flex flex-col gap-4"
        onSubmit={(e) => {
          e.preventDefault();
          save.mutate();
        }}
      >
        <Field label="Name" hint="For example: Website copy" error={errors.name}>
          {(p) => <Input {...p} value={name} maxLength={120} onChange={(e) => setName(e.target.value)} required autoFocus />}
        </Field>
        <Field label="Phase" hint="Choose “No phase” to keep the list outside the phases." error={errors.phase_id}>
          {(p) => (
            <NativeSelect {...p} value={phase} onChange={(e) => setPhase(e.target.value)}>
              <option value="">No phase</option>
              {phases.map((item) => (
                <option key={item.id} value={item.id}>
                  {item.name}
                </option>
              ))}
            </NativeSelect>
          )}
        </Field>
        {save.error && !Object.keys(errors).length ? <Alert variant="destructive">{errorText(save.error)}</Alert> : null}
        <FormActions>
          <Button variant="ghost" onClick={onClose}>
            Cancel
          </Button>
          <Button type="submit" disabled={save.isPending}>
            {save.isPending ? "Saving…" : list ? "Save" : "Create task list"}
          </Button>
        </FormActions>
      </form>
    </Modal>
  );
}
