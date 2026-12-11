"use client";

/** The planning parts of the task page: sub-tasks, "waits for" links, time, following and
 * the extra details (task list, start date, estimate, custom fields, repeat). */
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { PlusIcon, SparklesIcon, StarIcon, Trash2Icon, XIcon } from "lucide-react";
import { useState, type ReactNode } from "react";

import { ChoiceSelect, SavedDateInput } from "@/components/commit-inputs";
import { useConfirm } from "@/components/confirm-dialog";
import { CheckboxField, Field, type FieldControlProps } from "@/components/form";
import { IssueLink, StatusBadge, TypeIcon } from "@/components/issue/bits";
import { Detail } from "@/components/issue/detail";
import { TaskListSelect } from "@/components/issue/fields";
import { ErrorState, ListSkeleton, Section } from "@/components/page";
import { Progress, hours, outlineKey, useFields, useOutline } from "@/components/project/planning";
import { useMe } from "@/components/session";
import { Alert } from "@/components/ui/alert";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { NativeSelect } from "@/components/ui/native-select";
import { apiDelete, apiGet, apiPost, errorText } from "@/lib/api";
import { formatDueDate, todayIso } from "@/lib/format";
import { notify } from "@/lib/notify";
import type { CustomField, IssueDetail, LinkedIssue, Recurrence, TimeLog } from "@/lib/types";
import { cn } from "@/lib/utils";

type Saved = (issue: IssueDetail) => void;

function useRefreshPlan(projectKey: string) {
  const queryClient = useQueryClient();
  return () => {
    void queryClient.invalidateQueries({ queryKey: outlineKey(projectKey) });
    void queryClient.invalidateQueries({ queryKey: ["project", projectKey, "stats"] });
  };
}

export function FollowButton({ issue, canWrite, onSaved }: { issue: IssueDetail; canWrite: boolean; onSaved: Saved }) {
  const toggle = useMutation({
    mutationFn: () =>
      issue.is_following ? apiDelete<IssueDetail>(`/issues/${issue.key}/follow`) : apiPost<IssueDetail>(`/issues/${issue.key}/follow`),
    onSuccess: onSaved,
  });
  const names = issue.followers.map((f) => f.display_name).join(", ");
  return (
    <div className="flex min-w-0 flex-wrap items-center gap-2 text-sm">
      {canWrite ? (
        <Button size="sm" variant={issue.is_following ? "secondary" : "outline"} aria-pressed={issue.is_following} disabled={toggle.isPending} onClick={() => toggle.mutate()}>
          <StarIcon aria-hidden className={cn(issue.is_following && "fill-current text-warning")} />
          {issue.is_following ? "Following" : "Follow"}
        </Button>
      ) : null}
      <span className="min-w-0 text-muted-foreground" title={names}>
        {issue.followers.length
          ? `${issue.followers.length} follower${issue.followers.length === 1 ? "" : "s"}: ${names}`
          : "No followers yet. Followers are told when the status changes."}
      </span>
      {toggle.error ? (
        <span role="alert" className="text-destructive">
          {errorText(toggle.error)}
        </span>
      ) : null}
    </div>
  );
}

export function SubtasksPanel({ issue, canWrite, onChanged }: { issue: IssueDetail; canWrite: boolean; onChanged: () => void }) {
  const refreshPlan = useRefreshPlan(issue.project.key);
  const me = useMe();
  const [title, setTitle] = useState("");
  const add = useMutation({
    mutationFn: () => apiPost(`/projects/${issue.project.key}/issues`, { title, parent_task_id: issue.id }),
    onSuccess: () => {
      setTitle("");
      onChanged();
      refreshPlan();
      notify.success("Sub-task added.");
    },
  });
  // Meetings and AI (optional): suggestions only. A person adds the ones they want.
  const [ideas, setIdeas] = useState<string[] | null>(null);
  const suggest = useMutation({
    mutationFn: () => apiPost<{ items: string[] }>(`/issues/${issue.key}/ai/subtasks`),
    onSuccess: (data) => setIdeas(data.items),
  });
  const addIdea = useMutation({
    mutationFn: (idea: string) => apiPost(`/projects/${issue.project.key}/issues`, { title: idea, parent_task_id: issue.id }),
    onSuccess: (_created, idea) => {
      setIdeas((current) => current?.filter((item) => item !== idea) ?? null);
      onChanged();
      refreshPlan();
    },
  });
  const canSuggest = canWrite && me.ai.access && me.ai.ai_ready;
  if (issue.parent_task || issue.type === "epic") return null;
  const items = issue.subtask_items;
  return (
    <Section
      title={
        <>
          Sub-tasks
          {items.length ? (
            <span className="flex items-center gap-2 text-sm font-normal text-muted-foreground">
              {issue.subtasks.done} of {issue.subtasks.total} done <Progress percent={issue.percent_complete} />
            </span>
          ) : null}
        </>
      }
    >
      {items.length ? (
        <ul className="flex flex-col divide-y rounded-lg border bg-card">
          {items.map((sub) => (
            <li key={sub.id} className="flex flex-wrap items-center gap-2 px-3 py-2 text-sm">
              <TypeIcon type={sub.type} />
              <IssueLink issueKey={sub.key} className="font-mono text-xs text-muted-foreground" />
              <IssueLink issueKey={sub.key} className="min-w-0 flex-1 truncate">
                {sub.title}
              </IssueLink>
              <span className="text-muted-foreground">{sub.assignee?.display_name ?? "Unassigned"}</span>
              <StatusBadge status={sub.status} />
            </li>
          ))}
        </ul>
      ) : (
        <p className="text-sm text-muted-foreground">No sub-tasks. Break this task into smaller steps; progress then follows the steps.</p>
      )}
      {canWrite ? (
        <form
          className="flex flex-wrap items-center gap-2"
          onSubmit={(e) => {
            e.preventDefault();
            if (title.trim()) add.mutate();
          }}
        >
          <Input aria-label="New sub-task" placeholder="Add a sub-task and press Enter" value={title} maxLength={255} onChange={(e) => setTitle(e.target.value)} className="min-w-48 flex-1" />
          <Button type="submit" variant="outline" disabled={add.isPending || !title.trim()}>
            <PlusIcon aria-hidden />
            Add sub-task
          </Button>
          {canSuggest ? (
            <Button variant="ghost" disabled={suggest.isPending} title="Sends this task's title and description to the AI service." onClick={() => suggest.mutate()}>
              <SparklesIcon aria-hidden />
              {suggest.isPending ? "Thinking…" : "Suggest with AI"}
            </Button>
          ) : null}
        </form>
      ) : null}
      {ideas ? (
        <div className="rounded-lg border bg-muted p-3 text-sm">
          <div className="flex items-center justify-between gap-2">
            <p className="font-medium">{ideas.length ? "Suggested by AI. Add the ones you want." : "AI has nothing more to suggest for this task."}</p>
            <Button size="sm" variant="ghost" onClick={() => setIdeas(null)}>
              Close
            </Button>
          </div>
          {ideas.length ? (
            <ul className="mt-2 flex flex-col divide-y rounded-md border bg-card">
              {ideas.map((idea) => (
                <li key={idea} className="flex items-center gap-2 px-3 py-1.5">
                  <span className="min-w-0 flex-1">{idea}</span>
                  <Button size="sm" variant="outline" disabled={addIdea.isPending} onClick={() => addIdea.mutate(idea)}>
                    Add
                  </Button>
                </li>
              ))}
            </ul>
          ) : null}
        </div>
      ) : null}
      {add.error ?? suggest.error ?? addIdea.error ? <Alert variant="destructive">{errorText(add.error ?? suggest.error ?? addIdea.error)}</Alert> : null}
    </Section>
  );
}

export function DependenciesPanel({ issue, canWrite, onSaved }: { issue: IssueDetail; canWrite: boolean; onSaved: Saved }) {
  const refreshPlan = useRefreshPlan(issue.project.key);
  const outline = useOutline(issue.project.key, canWrite);
  const [chosen, setChosen] = useState("");
  const done = (next: IssueDetail) => {
    setChosen("");
    onSaved(next);
    refreshPlan();
  };
  const add = useMutation({
    mutationFn: () => apiPost<IssueDetail>(`/issues/${issue.key}/dependencies`, { predecessor_key: chosen }),
    onSuccess: (next) => {
      done(next);
      notify.success("Link added.");
    },
  });
  const remove = useMutation({
    mutationFn: (id: string) => apiDelete<IssueDetail>(`/issues/${issue.key}/dependencies/${id}`),
    onSuccess: (next) => {
      done(next);
      notify.success("Link removed.");
    },
  });
  if (issue.type === "epic") return null;
  const taken = new Set([issue.id, ...issue.blocked_by.map((b) => b.id), ...issue.blocks.map((b) => b.id)]);
  // Not itself, not a task already linked, and not its own parent or sub-tasks.
  const candidates = (outline.data?.tasks ?? []).filter(
    (t) => !taken.has(t.id) && t.type !== "epic" && t.parent_task?.id !== issue.id && t.id !== issue.parent_task?.id,
  );
  const waiting = issue.blocked_by.filter((b) => b.status.category !== "done");
  const row = (item: LinkedIssue, action?: ReactNode) => (
    <li key={item.id} className="flex flex-wrap items-center gap-2 px-3 py-2 text-sm">
      <IssueLink issueKey={item.key} className="font-mono text-xs text-muted-foreground" />
      <IssueLink issueKey={item.key} className="min-w-0 flex-1 truncate">
        {item.title}
      </IssueLink>
      {item.due_date ? <span className="text-muted-foreground">due {formatDueDate(item.due_date, false)}</span> : null}
      <StatusBadge status={item.status} />
      {action}
    </li>
  );
  return (
    <Section
      title={
        <>
          Dependencies
          {waiting.length && issue.status.category !== "done" ? <Badge variant="warning">Waiting for {waiting.length} task{waiting.length === 1 ? "" : "s"}</Badge> : null}
        </>
      }
      description="Tasks that must be finished before another can start."
    >
      <div className="grid gap-3 md:grid-cols-2">
        <div className="flex flex-col gap-1.5">
          <h3 className="text-sm font-medium text-muted-foreground">This task waits for</h3>
          {issue.blocked_by.length ? (
            <ul className="flex flex-col divide-y rounded-lg border bg-card">
              {issue.blocked_by.map((item) =>
                row(
                  item,
                  canWrite ? (
                    <Button size="icon-sm" variant="ghost" aria-label={`Remove the link to ${item.key}`} title="Remove this link" disabled={remove.isPending} onClick={() => remove.mutate(item.id)}>
                      <XIcon aria-hidden />
                    </Button>
                  ) : undefined,
                ),
              )}
            </ul>
          ) : (
            <p className="text-sm text-muted-foreground">Nothing. It can start any time.</p>
          )}
        </div>
        <div className="flex flex-col gap-1.5">
          <h3 className="text-sm font-medium text-muted-foreground">Tasks waiting for this one</h3>
          {issue.blocks.length ? (
            <ul className="flex flex-col divide-y rounded-lg border bg-card">{issue.blocks.map((item) => row(item))}</ul>
          ) : (
            <p className="text-sm text-muted-foreground">None.</p>
          )}
        </div>
      </div>
      {canWrite ? (
        <form
          className="flex flex-wrap items-center gap-2"
          onSubmit={(e) => {
            e.preventDefault();
            if (chosen) add.mutate();
          }}
        >
          {/* A native select: a project can have hundreds of tasks. */}
          <NativeSelect aria-label="Task this one waits for" value={chosen} onChange={(e) => setChosen(e.target.value)} wrapperClassName="max-w-md min-w-48 flex-1">
            <option value="">Choose a task this one waits for…</option>
            {candidates.map((task) => (
              <option key={task.id} value={task.key}>
                {task.key} {task.title}
              </option>
            ))}
          </NativeSelect>
          <Button type="submit" variant="outline" disabled={!chosen || add.isPending}>
            <PlusIcon aria-hidden />
            Add link
          </Button>
        </form>
      ) : null}
      {add.error || remove.error ? <Alert variant="destructive">{errorText(add.error ?? remove.error)}</Alert> : null}
    </Section>
  );
}

const APPROVAL = { pending: { label: "Waiting", tone: "neutral" }, approved: { label: "Approved", tone: "done" }, rejected: { label: "Rejected", tone: "destructive" } } as const;

/** Hours between two "HH:MM" times, or 0 when either is missing. */
export function spanHours(start: string, end: string): number {
  if (!start || !end) return 0;
  const minutes = (text: string) => Number(text.slice(0, 2)) * 60 + Number(text.slice(3, 5));
  return Math.round(((minutes(end) - minutes(start)) / 60) * 100) / 100;
}

export function TimePanel({ issue, canWrite, isAdmin, onChanged }: { issue: IssueDetail; canWrite: boolean; isAdmin: boolean; onChanged: () => void }) {
  const me = useMe();
  const queryClient = useQueryClient();
  const refreshPlan = useRefreshPlan(issue.project.key);
  const key = ["time-logs", issue.key];
  const logs = useQuery({
    queryKey: key,
    queryFn: () => apiGet<{ items: TimeLog[]; total_hours: number; billable_hours: number; rejected_hours: number }>(`/issues/${issue.key}/time-logs`),
  });
  const [form, setForm] = useState({ hours: "", log_date: todayIso(), start_time: "", end_time: "", note: "", is_billable: true });
  const span = spanHours(form.start_time, form.end_time);
  const badSpan = Boolean(form.start_time && form.end_time && span <= 0);
  const refresh = () => {
    void queryClient.invalidateQueries({ queryKey: key });
    void queryClient.invalidateQueries({ queryKey: ["timesheet"] });
    void queryClient.invalidateQueries({ queryKey: ["home"] });
    onChanged();
    refreshPlan();
  };
  const add = useMutation({
    mutationFn: () =>
      apiPost(`/issues/${issue.key}/time-logs`, {
        ...form,
        hours: form.hours ? Number(form.hours) : null,
        start_time: form.start_time || null,
        end_time: (form.start_time && form.end_time) || null,
      }),
    onSuccess: () => {
      setForm({ ...form, hours: "", start_time: "", end_time: "", note: "" });
      refresh();
      notify.success("Time logged.");
    },
  });
  const remove = useMutation({
    mutationFn: (id: string) => apiDelete(`/projects/${issue.project.key}/time-logs/${id}`),
    onSuccess: () => {
      refresh();
      notify.success("Time entry deleted.");
    },
  });
  const confirm = useConfirm();
  if (logs.isPending) return <ListSkeleton rows={3} />;
  if (logs.error) return <ErrorState error={logs.error} onRetry={() => void logs.refetch()} />;
  const estimate = issue.estimate_hours;
  return (
    <div className="flex flex-col gap-3">
      <p className="text-sm">
        <strong className="tabular-nums">{hours(logs.data.total_hours)}</strong> logged
        {estimate ? ` of ${hours(estimate)} planned` : ""} · {hours(logs.data.billable_hours)} billable
        {logs.data.rejected_hours ? (
          <span className="text-muted-foreground"> · {hours(logs.data.rejected_hours)} rejected, not counted</span>
        ) : null}
        {estimate && logs.data.total_hours > estimate ? <Badge variant="warning" className="ml-2">Over the estimate</Badge> : null}
      </p>
      {canWrite ? (
        <form
          className="grid grid-cols-2 gap-3 rounded-lg border bg-card p-3 sm:grid-cols-[6rem_10rem_8.5rem_8.5rem] sm:items-end"
          onSubmit={(e) => {
            e.preventDefault();
            add.mutate();
          }}
        >
          <Field label="Hours">
            {(props) => (
              <Input
                {...props}
                type="number"
                min={0.25}
                max={24}
                step={0.25}
                required={!(span > 0)}
                placeholder={span > 0 ? String(span) : undefined}
                value={form.hours}
                onChange={(e) => setForm({ ...form, hours: e.target.value })}
              />
            )}
          </Field>
          <Field label="Day">
            {(props) => <Input {...props} type="date" max={todayIso()} required value={form.log_date} onChange={(e) => setForm({ ...form, log_date: e.target.value })} />}
          </Field>
          <Field label="From" optional>
            {(props) => <Input {...props} type="time" value={form.start_time} onChange={(e) => setForm({ ...form, start_time: e.target.value })} />}
          </Field>
          <Field label="To">
            {(props) => (
              <Input
                {...props}
                type="time"
                disabled={!form.start_time}
                aria-invalid={badSpan || undefined}
                value={form.start_time ? form.end_time : ""}
                onChange={(e) => setForm({ ...form, end_time: e.target.value })}
              />
            )}
          </Field>
          <Field label="Note" optional className="col-span-2">
            {(props) => <Input {...props} value={form.note} maxLength={500} onChange={(e) => setForm({ ...form, note: e.target.value })} />}
          </Field>
          <CheckboxField label="Billable" checked={form.is_billable} onCheckedChange={(is_billable) => setForm({ ...form, is_billable })} className="h-9 items-center" />
          <Button type="submit" disabled={add.isPending || badSpan || !(form.hours || span > 0)}>
            {add.isPending ? "Logging…" : "Log time"}
          </Button>
          <p className={cn("col-span-full text-xs", badSpan ? "text-destructive" : "text-muted-foreground")}>
            {badSpan
              ? "The end time must be after the start time."
              : "From and To say when you did the work. Leave Hours empty and they are worked out from the times."}
          </p>
        </form>
      ) : null}
      {add.error || remove.error ? <Alert variant="destructive">{errorText(add.error ?? remove.error)}</Alert> : null}
      {logs.data.items.length ? (
        <ul className="flex flex-col divide-y rounded-lg border bg-card text-sm">
          {logs.data.items.map((log) => (
            <li
              key={log.id}
              className={cn("flex flex-wrap items-center gap-x-3 gap-y-1 px-3 py-2", log.approval === "rejected" && "bg-muted/50 text-muted-foreground")}
              title={log.approval === "rejected" ? "Rejected: kept as a record, not counted in the time logged" : undefined}
            >
              <span className="w-24 whitespace-nowrap text-muted-foreground">{formatDueDate(log.log_date, false)}</span>
              <span className="w-24 whitespace-nowrap tabular-nums text-muted-foreground">
                {log.start_time ? (log.end_time ? `${log.start_time}–${log.end_time}` : `from ${log.start_time}`) : ""}
              </span>
              <span className={cn("w-14 font-medium tabular-nums", log.approval === "rejected" && "line-through")}>{hours(log.hours)}</span>
              <span className="min-w-0 flex-1 truncate">
                {log.user.display_name}
                {log.note ? <span className="text-muted-foreground"> · {log.note}</span> : null}
              </span>
              {log.is_billable ? null : <Badge>Not billable</Badge>}
              <Badge variant={APPROVAL[log.approval].tone}>{APPROVAL[log.approval].label}</Badge>
              {canWrite && ((log.user.id === me.user.id && log.approval !== "approved") || isAdmin) ? (
                <Button
                  size="icon-sm"
                  variant="ghost"
                  aria-label="Delete this time entry"
                  title="Delete this time entry"
                  disabled={remove.isPending}
                  onClick={async () => {
                    const ok = await confirm({
                      title: "Delete this time entry?",
                      description: `${hours(log.hours)} on ${formatDueDate(log.log_date, false)} by ${log.user.display_name}. This cannot be undone.`,
                      confirmLabel: "Delete",
                      destructive: true,
                    });
                    if (ok) remove.mutate(log.id);
                  }}
                >
                  <Trash2Icon aria-hidden />
                </Button>
              ) : null}
            </li>
          ))}
        </ul>
      ) : (
        <p className="text-sm text-muted-foreground">No time has been logged on this task.</p>
      )}
    </div>
  );
}

/** More rows for the Details panel of an item (components/issue/detail.tsx explains Detail). */
export function PlanningDetails({
  issue,
  canWrite,
  patch,
}: {
  issue: IssueDetail;
  canWrite: boolean;
  patch: (changes: Record<string, unknown>) => void;
}) {
  const outline = useOutline(issue.project.key, canWrite && !issue.parent_task);
  const fields = useFields(issue.project.key);
  const none = <span className="text-muted-foreground">None</span>;
  let taskList: ReactNode | ((props: FieldControlProps) => ReactNode) = none;
  if (issue.parent_task) {
    taskList = <span>{issue.task_list ? issue.task_list.name : "None"} (from its parent task)</span>;
  } else if (canWrite) {
    taskList = (props) => (
      <TaskListSelect
        {...props}
        projectKey={issue.project.key}
        lists={outline.data?.task_lists ?? (issue.task_list ? [{ id: issue.task_list.id, name: issue.task_list.name, phase_id: null }] : [])}
        phases={outline.data?.phases ?? []}
        value={issue.task_list?.id ?? null}
        onChange={(id) => patch({ task_list_id: id })}
      />
    );
  } else if (issue.task_list) {
    taskList = (
      <span>
        {issue.task_list.phase ? `${issue.task_list.phase.name} / ` : ""}
        {issue.task_list.name}
      </span>
    );
  }
  return (
    <>
      <Detail label="Start date">
        {canWrite
          ? (props) => <SavedDateInput {...props} value={issue.start_date} onSave={(start) => patch({ start_date: start })} />
          : issue.start_date
            ? <span>{formatDueDate(issue.start_date)}</span>
            : none}
      </Detail>
      {issue.type !== "epic" ? <Detail label="Task list">{taskList}</Detail> : null}
      <Detail label="Estimate (hours)">
        {canWrite
          ? (props) => (
              <Input
                {...props}
                type="number"
                min={0}
                max={9999}
                step={0.5}
                defaultValue={issue.estimate_hours ?? ""}
                key={`${issue.id}-estimate-${issue.estimate_hours}`}
                onBlur={(e) => {
                  const next = e.target.value === "" ? null : Number(e.target.value);
                  if (next !== issue.estimate_hours) patch({ estimate_hours: next });
                }}
              />
            )
          : <span>{hours(issue.estimate_hours)}</span>}
      </Detail>
      <Detail label="Time logged">
        <span className="tabular-nums">
          {hours(issue.logged_hours)}
          {issue.estimate_hours ? ` of ${hours(issue.estimate_hours)}` : ""}
        </span>
      </Detail>
      {(fields.data ?? []).map((field) => (
        <Detail key={field.id} label={field.name}>
          {canWrite
            ? (props) => <CustomFieldInput {...props} field={field} value={issue.custom_fields[field.id]} canWrite issueId={issue.id} onChange={(value) => patch({ custom_fields: { [field.id]: value } })} />
            : <CustomFieldInput field={field} value={issue.custom_fields[field.id]} canWrite={false} issueId={issue.id} onChange={() => undefined} />}
        </Detail>
      ))}
      {issue.type !== "epic" ? (
        <Detail label="Repeat">
          {canWrite
            ? (props) => <RepeatControl {...props} value={issue.recurrence} canWrite onChange={(recurrence) => patch({ recurrence })} />
            : <RepeatControl value={issue.recurrence} canWrite={false} onChange={() => undefined} />}
        </Detail>
      ) : null}
    </>
  );
}

function CustomFieldInput({
  field,
  value,
  canWrite,
  issueId,
  onChange,
  ...control
}: Partial<FieldControlProps> & {
  field: CustomField;
  value: string | number | undefined;
  canWrite: boolean;
  issueId: string;
  onChange: (value: string) => void;
}) {
  if (!canWrite) {
    if (value === undefined || value === "") return <span className="text-muted-foreground">None</span>;
    return <span>{field.kind === "date" ? formatDueDate(String(value)) : String(value)}</span>;
  }
  if (field.kind === "select") {
    return (
      <ChoiceSelect {...control} value={value === undefined ? "" : String(value)} onChoose={onChange}>
        <option value="">None</option>
        {field.options.map((option) => (
          <option key={option} value={option}>
            {option}
          </option>
        ))}
      </ChoiceSelect>
    );
  }
  if (field.kind === "date") {
    return <SavedDateInput {...control} value={value === undefined || value === "" ? null : String(value)} onSave={(day) => onChange(day ?? "")} />;
  }
  return (
    <Input
      {...control}
      type={field.kind === "number" ? "number" : "text"}
      defaultValue={value ?? ""}
      key={`${issueId}-${field.id}-${value ?? ""}`}
      maxLength={500}
      onBlur={(e) => {
        if (e.target.value !== String(value ?? "")) onChange(e.target.value);
      }}
    />
  );
}

const UNIT_LABEL = { day: "day", week: "week", month: "month" } as const;

function RepeatControl({
  value,
  canWrite,
  onChange,
  ...control
}: Partial<FieldControlProps> & { value: Recurrence | null; canWrite: boolean; onChange: (value: Recurrence | null) => void }) {
  const text = value
    ? `Every ${value.interval === 1 ? "" : `${value.interval} `}${UNIT_LABEL[value.unit]}${value.interval === 1 ? "" : "s"}${value.remaining ? `, ${value.remaining} more time${value.remaining === 1 ? "" : "s"}` : ""}`
    : "Does not repeat";
  if (!canWrite) return <span>{text}</span>;
  return (
    <div className="flex flex-col gap-1">
      <ChoiceSelect
        {...control}
        value={value ? value.unit : ""}
        onChoose={(unit) => onChange(unit ? { unit: unit as Recurrence["unit"], interval: value?.interval ?? 1, remaining: value?.remaining ?? null } : null)}
      >
        <option value="">Does not repeat</option>
        <option value="day">Every day</option>
        <option value="week">Every week</option>
        <option value="month">Every month</option>
      </ChoiceSelect>
      {value ? <span className="text-xs text-muted-foreground">Finishing this task creates the next one, with its dates moved on.</span> : null}
    </div>
  );
}
