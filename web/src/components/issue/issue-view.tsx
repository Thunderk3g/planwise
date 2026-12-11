"use client";

import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { ChevronDownIcon, ChevronUpIcon, PencilIcon, SparklesIcon, Trash2Icon } from "lucide-react";
import { useId, useState } from "react";

import { ChoiceSelect, SavedDateInput } from "@/components/commit-inputs";
import { ConfirmDialog } from "@/components/confirm-dialog";
import { Field, FormActions } from "@/components/form";
import { Attachments } from "@/components/issue/attachments";
import { DueDate, IssueLink, LabelChip, Markdown, Person, PriorityLabel, RepeatIcon, StatusBadge, TypeIcon, TypeLabel } from "@/components/issue/bits";
import { Comments } from "@/components/issue/comments";
import { Detail } from "@/components/issue/detail";
import {
  EpicSelect,
  LabelPicker,
  PersonSelect,
  PrioritySelect,
  StatusSelect,
  TypeSelect,
} from "@/components/issue/fields";
import { History } from "@/components/issue/history";
import { DependenciesPanel, FollowButton, PlanningDetails, SubtasksPanel, TimePanel } from "@/components/issue/planning-panels";
import { useUploader } from "@/components/issue/uploads";
import { MarkdownEditor } from "@/components/markdown-editor";
import { Breadcrumbs, ErrorState, Section, type Crumb } from "@/components/page";
import { activePeople, useLabels, useMembers, useStatuses } from "@/components/project/data";
import { useMe } from "@/components/session";
import { TicketPanel } from "@/components/tickets/ticket-panel";
import { Alert, AlertActions } from "@/components/ui/alert";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Skeleton } from "@/components/ui/skeleton";
import { Tabs, TabsContent, TabsList, TabsTrigger } from "@/components/ui/tabs";
import { ApiError, apiDelete, apiGet, apiPatch, apiPost, errorText, fieldErrors } from "@/lib/api";
import { markProjectStale, progressChanged, refreshProgress } from "@/lib/progress";
import { useDraft } from "@/lib/drafts";
import { formatDate, formatDateTime, formatDueDate } from "@/lib/format";
import { notify } from "@/lib/notify";
import type { IssueDetail, Project, Sprint } from "@/lib/types";
import { cn } from "@/lib/utils";

export function issueQueryKey(key: string) {
  return ["issue", key] as const;
}

type Conflict = { conflicts: Record<string, unknown>; issue: IssueDetail };

function conflictOf(error: unknown): Conflict | null {
  if (error instanceof ApiError && error.code === "edit_conflict") return error.details as unknown as Conflict;
  return null;
}

export function IssueView({ issueKey }: { issueKey: string }) {
  const queryClient = useQueryClient();
  const issueQuery = useQuery({
    queryKey: issueQueryKey(issueKey),
    queryFn: () => apiGet<IssueDetail>(`/issues/${encodeURIComponent(issueKey)}`),
  });
  const issue = issueQuery.data;
  const projectKey = issue?.project.key ?? "";
  const projectQuery = useQuery({
    queryKey: ["project", projectKey],
    queryFn: () => apiGet<Project>(`/projects/${projectKey}`),
    enabled: !!issue,
  });
  const statuses = useStatuses(projectKey, !!issue);
  const labels = useLabels(projectKey, !!issue);
  const members = useMembers(projectKey, !!issue);
  const [error, setError] = useState<string | null>(null);
  const [allDetails, setAllDetails] = useState(false);
  const moreId = useId();
  const uploader = useUploader(projectKey);

  const setIssue = (next: IssueDetail) => {
    queryClient.setQueryData(issueQueryKey(issueKey), { ...next, role: issue?.role });
    void queryClient.invalidateQueries({ queryKey: ["issues"] });
    void queryClient.invalidateQueries({ queryKey: ["history", issueKey] });
    // Status, sprint, title, delete and restore all change what the board shows.
    void queryClient.invalidateQueries({ queryKey: ["board", next.project.key] });
    // A new status (or list, epic, sprint, delete, restore) changes the project's percentage
    // complete wherever it is shown. Any other field only makes those screens out of date.
    if (progressChanged(issue, next)) refreshProgress(queryClient, next.project.key);
    else markProjectStale(queryClient, next.project.key);
  };

  // Every control in the Details panel saves as soon as it changes. A toast confirms it; a
  // failure stays in the panel, next to the control, until the next change.
  const patch = useMutation({
    // One change to an item at a time, in the order they were made: two saves in flight
    // could answer out of order and leave the older state on screen.
    scope: { id: `issue:${issueKey}` },
    mutationFn: (changes: Record<string, unknown>) => apiPatch<IssueDetail>(`/issues/${issueKey}`, changes),
    onMutate: () => setError(null),
    onSuccess: (data, changes) => {
      setIssue(data);
      notify.success(`${SAVED[Object.keys(changes)[0]] ?? "Change"} saved.`, { id: "issue-saved" });
    },
    onError: (err) => setError(errorText(err)),
  });

  if (issueQuery.isPending) return <IssueSkeleton />;
  if (issueQuery.error) {
    return <ErrorState error={issueQuery.error} what={issueKey.toUpperCase()} onRetry={() => void issueQuery.refetch()} back={{ href: "/projects", label: "See projects" }} />;
  }
  if (!issue) return null;

  const project = projectQuery.data;
  const role = issue.role ?? project?.role ?? null;
  const archived = project?.is_archived ?? false;
  const hidden = !!issue.deleted_at;
  const canWrite = (role === "member" || role === "admin") && !archived && !hidden;
  const isAdmin = role === "admin";
  const people = activePeople(members.data);
  const reload = () => void queryClient.invalidateQueries({ queryKey: issueQueryKey(issueKey) });
  const none = <span className="text-muted-foreground">None</span>;
  const crumbs: Crumb[] = [
    { label: "Projects", href: "/projects" },
    { label: issue.project.name, href: `/p/${issue.project.key}` },
    ...(issue.parent ? [{ label: issue.parent.key, href: `/i/${issue.parent.key}` }] : []),
    ...(issue.task_list
      ? [{ label: `${issue.task_list.phase ? `${issue.task_list.phase.name} / ` : ""}${issue.task_list.name}`, href: `/p/${issue.project.key}/tasks` }]
      : []),
    ...(issue.parent_task ? [{ label: `${issue.parent_task.key} ${issue.parent_task.title}`, href: `/i/${issue.parent_task.key}` }] : []),
    { label: issue.key },
  ];

  return (
    <div className="flex flex-col gap-4">
      <Breadcrumbs items={crumbs} />
      {hidden ? <HiddenBanner issue={issue} isAdmin={isAdmin && !archived} onRestored={setIssue} /> : null}
      {archived ? <Alert variant="warning">This project is archived, so this item can&apos;t be changed.</Alert> : null}
      {issue.next_occurrence ? <NextCopy next={issue.next_occurrence} /> : null}
      {/* In the page's order the Details come right after the title, which is where a phone
          shows them. On a wide screen they move to a column on the right and stay in view. */}
      <div className="grid gap-x-6 gap-y-5 lg:grid-cols-[minmax(0,1fr)_19rem] lg:grid-rows-[auto_1fr]">
        <div className="flex min-w-0 flex-col gap-3 lg:col-start-1 lg:row-start-1">
          <TitleEditor issue={issue} canWrite={canWrite} onSaved={setIssue} />
          <div className="flex flex-wrap items-center gap-2">
            {role === "viewer" ? <Badge>View only</Badge> : null}
            {hidden ? null : <FollowButton issue={issue} canWrite={canWrite} onSaved={setIssue} />}
          </div>
        </div>
        {/* The side column. On a help-desk ticket the ticket panel sits above the Details. It is
            short (its extras fold away), so Status and Assignee stay on screen, and the column
            stays in view like on any other item: it scrolls inside itself when it is taller. */}
        <div
          className={cn(
            "flex min-w-0 flex-col gap-4 lg:col-start-2 lg:row-span-2 lg:row-start-1 lg:self-start",
            "lg:sticky lg:top-18 lg:max-h-[calc(100dvh-5.5rem)] lg:overflow-y-auto lg:[scrollbar-width:thin]",
          )}
        >
        {issue.ticket ? (
          <TicketPanel
            issueKey={issue.key}
            projectKey={issue.project.key}
            ticket={issue.ticket}
            category={issue.status.category}
            canWrite={canWrite}
            onChanged={(ticket) => queryClient.setQueryData<IssueDetail>(issueQueryKey(issueKey), (old) => (old ? { ...old, ticket } : old))}
            onTimeLogged={reload}
          />
        ) : null}
        <aside aria-label="Details" className="flex flex-col gap-3 rounded-lg border bg-card p-4 shadow-xs">
          <h2 className="text-sm font-semibold">Details</h2>
          {error ? <Alert variant="destructive">{error}</Alert> : null}
          <div className="grid grid-cols-2 gap-x-3 gap-y-4 lg:grid-cols-1">
            <Detail label="Status">
              {canWrite && statuses.data
                ? (props) => <StatusSelect {...props} statuses={statuses.data} value={issue.status.id} onChange={(id) => patch.mutate({ status_id: id })} />
                : <StatusBadge status={issue.status} />}
            </Detail>
            <Detail label="Assignee">
              {canWrite
                ? (props) => <PersonSelect {...props} people={people} current={issue.assignee} value={issue.assignee?.id ?? null} onChange={(id) => patch.mutate({ assignee_id: id })} />
                : <Person person={issue.assignee} />}
            </Detail>
            <Detail label="Priority">
              {canWrite
                ? (props) => <PrioritySelect {...props} value={issue.priority} onChange={(priority) => patch.mutate({ priority })} />
                : <PriorityLabel priority={issue.priority} />}
            </Detail>
            <Detail label="Due date">
              {canWrite
                ? (props) => <SavedDateInput {...props} value={issue.due_date} onSave={(due) => patch.mutate({ due_date: due })} />
                : issue.due_date
                  ? <DueDate due={issue.due_date} category={issue.status.category} />
                  : none}
            </Detail>
            {/* The rest is folded away on a phone until asked for, so the description is not
                pushed off the screen. */}
            <div id={moreId} className={cn("col-span-2 grid grid-cols-2 gap-x-3 gap-y-4 lg:col-span-1 lg:grid-cols-1", !allDetails && "max-lg:hidden")}>
              <PlanningDetails issue={issue} canWrite={canWrite} patch={(changes) => patch.mutate(changes)} />
              <div className="col-span-2 lg:col-span-1">
                <Detail label="Labels">
                  {canWrite
                    ? (props) => <LabelPicker {...props} labels={labels.data ?? []} value={issue.labels.map((l) => l.id)} onChange={(ids) => patch.mutate({ label_ids: ids })} />
                    : issue.labels.length
                      ? <div className="flex flex-wrap gap-1">{issue.labels.map((l) => <LabelChip key={l.id} label={l} />)}</div>
                      : none}
                </Detail>
              </div>
              <Detail label="Type">
                {canWrite
                  ? (props) => <TypeSelect {...props} value={issue.type} onChange={(type) => patch.mutate({ type })} />
                  : <TypeLabel type={issue.type} />}
              </Detail>
              {issue.type !== "epic" ? (
                <Detail label="Epic">
                  {canWrite
                    ? (props) => <EpicSelect {...props} projectKey={issue.project.key} value={issue.parent?.id ?? null} excludeId={issue.id} onChange={(id) => patch.mutate({ parent_id: id })} />
                    : issue.parent
                      ? <IssueLink issueKey={issue.parent.key}>{`${issue.parent.key} ${issue.parent.title}`}</IssueLink>
                      : none}
                </Detail>
              ) : null}
              {project?.sprints_enabled ? (
                <Detail label="Sprint">
                  {canWrite
                    ? (props) => <SprintSelect {...props} projectKey={issue.project.key} value={issue.sprint_id} onChange={(id) => patch.mutate({ sprint_id: id })} />
                    : <SprintName projectKey={issue.project.key} id={issue.sprint_id} />}
                </Detail>
              ) : null}
              {project?.story_points_enabled ? (
                <Detail label="Story points">
                  {canWrite
                    ? (props) => (
                        <Input
                          {...props}
                          type="number"
                          min={0}
                          max={999}
                          defaultValue={issue.story_points ?? ""}
                          key={`${issue.id}-${issue.story_points}`}
                          onBlur={(e) => {
                            const next = e.target.value === "" ? null : Number(e.target.value);
                            if (next !== issue.story_points) patch.mutate({ story_points: next });
                          }}
                        />
                      )
                    : <span>{issue.story_points ?? "None"}</span>}
                </Detail>
              ) : null}
              <div className="col-span-2 flex flex-col gap-1 border-t pt-3 text-xs text-muted-foreground lg:col-span-1">
                <span>Reported by {issue.reporter?.display_name ?? "someone"}</span>
                <span>Created {formatDateTime(issue.created_at)}</span>
                <span>Updated {formatDateTime(issue.updated_at)}</span>
              </div>
              {isAdmin && !hidden && !archived ? (
                <div className="col-span-2 lg:col-span-1">
                  <DeleteIssue issue={issue} onDeleted={setIssue} />
                </div>
              ) : null}
            </div>
          </div>
          <Button variant="ghost" size="sm" className="self-start lg:hidden" aria-expanded={allDetails} aria-controls={moreId} onClick={() => setAllDetails((open) => !open)}>
            {allDetails ? <ChevronUpIcon aria-hidden /> : <ChevronDownIcon aria-hidden />}
            {allDetails ? "Show fewer details" : "Show all details"}
          </Button>
        </aside>
        </div>
        <div className="flex min-w-0 flex-col gap-6 lg:col-start-1 lg:row-start-2">
          <DescriptionEditor issue={issue} canWrite={canWrite} people={people} onSaved={setIssue} onUpload={uploader} />
          <Attachments issue={issue} canWrite={canWrite} isAdmin={isAdmin} />
          {issue.children ? <Children issue={issue} /> : null}
          <SubtasksPanel issue={issue} canWrite={canWrite} onChanged={reload} />
          <DependenciesPanel issue={issue} canWrite={canWrite} onSaved={setIssue} />
          <Tabs defaultValue="comments" className="gap-3">
            <TabsList variant="line" aria-label="Activity" className="w-full justify-start border-b">
              <TabsTrigger value="comments" className="flex-none px-3">
                {issue.ticket ? "Conversation" : "Comments"}
              </TabsTrigger>
              <TabsTrigger value="time" className="flex-none px-3">
                {`Time${issue.logged_hours ? ` (${issue.logged_hours} h)` : ""}`}
              </TabsTrigger>
              <TabsTrigger value="history" className="flex-none px-3">
                History
              </TabsTrigger>
            </TabsList>
            <TabsContent value="comments">
              <Comments issue={issue} canWrite={canWrite} people={people} />
            </TabsContent>
            <TabsContent value="time">
              <TimePanel issue={issue} canWrite={canWrite} isAdmin={isAdmin} onChanged={reload} />
            </TabsContent>
            <TabsContent value="history">
              <History issueKey={issue.key} version={issue.updated_at} />
            </TabsContent>
          </Tabs>
        </div>
      </div>
    </div>
  );
}

/** What the toast calls each field after an inline save: "Status saved." */
const SAVED: Record<string, string> = {
  status_id: "Status",
  assignee_id: "Assignee",
  priority: "Priority",
  due_date: "Due date",
  start_date: "Start date",
  task_list_id: "Task list",
  estimate_hours: "Estimate",
  custom_fields: "Field",
  recurrence: "Repeat",
  label_ids: "Labels",
  type: "Type",
  parent_id: "Epic",
  sprint_id: "Sprint",
  story_points: "Story points",
};

/** The page while the item loads: the same two columns, so nothing jumps when it arrives. */
function IssueSkeleton() {
  return (
    <div role="status" aria-busy="true" className="flex flex-col gap-4">
      <span className="sr-only">Loading the item</span>
      <Skeleton className="h-4 w-64 max-w-full" />
      <div className="grid gap-x-6 gap-y-5 lg:grid-cols-[minmax(0,1fr)_19rem]">
        <div className="flex flex-col gap-4">
          <Skeleton className="h-8 w-4/5" />
          <Skeleton className="h-8 w-28" />
          <Skeleton className="mt-2 h-5 w-32" />
          <Skeleton className="h-4 w-full" />
          <Skeleton className="h-4 w-full" />
          <Skeleton className="h-4 w-3/5" />
        </div>
        <div className="flex flex-col gap-4 rounded-lg border bg-card p-4">
          {[0, 1, 2, 3].map((i) => (
            <div key={i} className="flex flex-col gap-1.5">
              <Skeleton className="h-3 w-16" />
              <Skeleton className="h-9 w-full" />
            </div>
          ))}
        </div>
      </div>
    </div>
  );
}

/** A finished repeating item: say where its next copy went (B-01). */
function NextCopy({ next }: { next: NonNullable<IssueDetail["next_occurrence"]> }) {
  return (
    <Alert variant="info">
      This item repeats, so finishing it created the next copy: <IssueLink issueKey={next.key} /> in {next.status}
      {next.due_date ? `, due ${formatDueDate(next.due_date)}` : ""}. To stop the repeats, open that copy and set Repeat to
      &quot;Does not repeat&quot;.
    </Alert>
  );
}

function HiddenBanner({ issue, isAdmin, onRestored }: { issue: IssueDetail; isAdmin: boolean; onRestored: (i: IssueDetail) => void }) {
  const restore = useMutation({
    mutationFn: () => apiPost<IssueDetail>(`/issues/${issue.key}/restore`),
    onSuccess: (data) => {
      onRestored(data);
      notify.success(`${issue.key} restored.`);
    },
  });
  return (
    <Alert variant="warning">
      Deleted by {issue.deleted_by?.display_name ?? "someone"} on {formatDate(issue.deleted_at)}.
      {isAdmin ? " Restore it to put it back on boards and lists." : " A project admin can restore it."}
      {restore.error ? <p className="text-destructive">{errorText(restore.error)}</p> : null}
      {isAdmin ? (
        <AlertActions>
          <Button size="sm" variant="outline" disabled={restore.isPending} onClick={() => restore.mutate()}>
            {restore.isPending ? "Restoring…" : "Restore"}
          </Button>
        </AlertActions>
      ) : null}
    </Alert>
  );
}

function DeleteIssue({ issue, onDeleted }: { issue: IssueDetail; onDeleted: (i: IssueDetail) => void }) {
  const [confirming, setConfirming] = useState(false);
  const remove = useMutation({
    mutationFn: () => apiDelete<IssueDetail>(`/issues/${issue.key}`),
    onSuccess: (data) => {
      setConfirming(false);
      onDeleted(data);
      notify.success(`${issue.key} deleted.`);
    },
  });
  return (
    <>
      <Button variant="ghost" size="sm" className="-ml-2 text-destructive hover:bg-destructive/10 hover:text-destructive" onClick={() => setConfirming(true)}>
        <Trash2Icon aria-hidden />
        Delete…
      </Button>
      <ConfirmDialog
        open={confirming}
        onOpenChange={setConfirming}
        title={`Delete ${issue.key}?`}
        description="It disappears from boards and lists. Project admins can restore it later; its history is kept."
        confirmLabel="Delete"
        destructive
        pending={remove.isPending}
        error={remove.error}
        onConfirm={() => remove.mutate()}
      />
    </>
  );
}

function TitleEditor({ issue, canWrite, onSaved }: { issue: IssueDetail; canWrite: boolean; onSaved: (i: IssueDetail) => void }) {
  const me = useMe();
  const draft = useDraft<{ text: string; base: string } | null>(me.user.id, `issue:${issue.id}:title`, null);
  const editing = draft.value !== null;
  const [conflict, setConflict] = useState<string | null>(null);
  const save = useMutation({
    mutationFn: (body: { title: string; title_base: string }) => apiPatch<IssueDetail>(`/issues/${issue.key}`, body),
    onSuccess: (data) => {
      draft.clear();
      draft.reset(null);
      setConflict(null);
      onSaved(data);
      notify.success("Title saved.");
    },
    onError: (err) => {
      const c = conflictOf(err);
      if (c && typeof c.conflicts.title === "string") {
        setConflict(c.conflicts.title);
        onSaved(c.issue);
      }
    },
  });
  const errors = fieldErrors(save.error);

  const stop = () => {
    draft.clear();
    draft.reset(null);
    setConflict(null);
  };

  if (!editing) {
    return (
      <div className="flex items-start gap-2">
        <TypeIcon type={issue.type} className="mt-1.5" />
        <h1 className="min-w-0 flex-1 text-[1.375rem] leading-tight font-bold tracking-tight break-words sm:text-[1.625rem]">
          <span className="mr-2 font-mono text-base font-normal text-muted-foreground">{issue.key}</span>
          {issue.title}
          <RepeatIcon recurrence={issue.recurrence} className="ml-2 align-middle" />
        </h1>
        {canWrite ? (
          <Button variant="ghost" size="sm" onClick={() => draft.setValue({ text: issue.title, base: issue.title })}>
            <PencilIcon aria-hidden />
            Edit title
          </Button>
        ) : null}
      </div>
    );
  }
  const value = draft.value!;
  return (
    <form
      className="flex flex-col gap-3"
      onSubmit={(e) => {
        e.preventDefault();
        save.mutate({ title: value.text, title_base: value.base });
      }}
    >
      <Field label="Title" error={errors.title}>
        {(props) => <Input {...props} value={value.text} maxLength={255} autoFocus onChange={(e) => draft.setValue({ ...value, text: e.target.value })} />}
      </Field>
      {conflict !== null ? (
        <Alert variant="warning">
          Someone else changed the title to “{conflict}” while you were editing. Your text is kept above.
          <AlertActions>
            <Button size="sm" onClick={() => save.mutate({ title: value.text, title_base: conflict })}>
              Save mine anyway
            </Button>
            <Button size="sm" variant="outline" onClick={stop}>
              Use theirs
            </Button>
          </AlertActions>
        </Alert>
      ) : save.error && !conflictOf(save.error) && !errors.title ? (
        <Alert variant="destructive">{errorText(save.error)}</Alert>
      ) : null}
      <FormActions className="sm:justify-start">
        <Button type="submit" size="sm" disabled={save.isPending}>
          {save.isPending ? "Saving…" : "Save"}
        </Button>
        <Button size="sm" variant="ghost" onClick={stop}>
          Cancel
        </Button>
      </FormActions>
    </form>
  );
}

function DescriptionEditor({
  issue,
  canWrite,
  people,
  onSaved,
  onUpload,
}: {
  issue: IssueDetail;
  canWrite: boolean;
  people: { id: string; display_name: string }[];
  onSaved: (i: IssueDetail) => void;
  onUpload?: (files: File[]) => Promise<string[]>;
}) {
  const me = useMe();
  const draft = useDraft<{ text: string; baseHash: string } | null>(me.user.id, `issue:${issue.id}:description`, null);
  const editing = draft.value !== null;
  const [theirs, setTheirs] = useState<{ text: string; hash: string } | null>(null);
  // Meetings and AI (optional): a draft to read and change. Nothing is saved until Save.
  const [fromAi, setFromAi] = useState(false);
  const aiDraft = useMutation({
    mutationFn: () => apiPost<{ text: string }>(`/issues/${issue.key}/ai/description`),
    onSuccess: (data) => {
      setFromAi(true);
      draft.setValue({ text: data.text, baseHash: issue.description_hash });
    },
  });
  const canDraft = canWrite && me.ai.access && me.ai.ai_ready;
  const save = useMutation({
    mutationFn: (body: { description_md: string; description_base_hash: string }) => apiPatch<IssueDetail>(`/issues/${issue.key}`, body),
    onSuccess: (data) => {
      draft.clear();
      draft.reset(null);
      setFromAi(false);
      setTheirs(null);
      onSaved(data);
      notify.success("Description saved.");
    },
    onError: (err) => {
      const c = conflictOf(err);
      const other = c?.conflicts.description_md as { text: string; hash: string } | undefined;
      if (c && other) {
        setTheirs(other);
        onSaved(c.issue);
      }
    },
  });

  const stop = () => {
    draft.clear();
    draft.reset(null);
    setFromAi(false);
    setTheirs(null);
  };

  return (
    <Section
      title="Description"
      actions={
        canWrite && !editing ? (
          <>
            {canDraft ? (
              <Button variant="ghost" size="sm" disabled={aiDraft.isPending} title="Sends this task's title and description to the AI service." onClick={() => aiDraft.mutate()}>
                <SparklesIcon aria-hidden />
                {aiDraft.isPending ? "Drafting…" : "Draft with AI"}
              </Button>
            ) : null}
            <Button variant="ghost" size="sm" onClick={() => draft.setValue({ text: issue.description_md, baseHash: issue.description_hash })}>
              <PencilIcon aria-hidden />
              Edit
            </Button>
          </>
        ) : null
      }
    >
      {aiDraft.error && !editing ? <Alert variant="destructive">{errorText(aiDraft.error)}</Alert> : null}
      {editing ? (
        <div className="flex flex-col gap-3">
          {fromAi ? (
            <Alert variant="info">This draft was written by AI. Read it and change what is wrong; nothing is saved until you press Save. Cancel keeps the description as it was.</Alert>
          ) : draft.restored ? (
            <Alert variant="info">We kept the changes you hadn&apos;t saved.</Alert>
          ) : null}
          <MarkdownEditor
            label="Description"
            value={draft.value!.text}
            onChange={(text) => draft.setValue({ ...draft.value!, text })}
            people={people}
            onUpload={onUpload}
            rows={12}
            autoFocus
          />
          {theirs ? (
            <Alert variant="warning">
              <p>Someone else changed the description while you were editing. Your text is kept in the editor; theirs is below.</p>
              <div className="mt-2 max-h-64 overflow-y-auto rounded-md border bg-background p-2 text-sm whitespace-pre-wrap">{theirs.text || "(empty)"}</div>
              <AlertActions>
                <Button size="sm" onClick={() => save.mutate({ description_md: draft.value!.text, description_base_hash: theirs.hash })}>
                  Save mine anyway
                </Button>
                <Button size="sm" variant="outline" onClick={stop}>
                  Use theirs
                </Button>
              </AlertActions>
            </Alert>
          ) : save.error && !conflictOf(save.error) ? (
            <Alert variant="destructive">{errorText(save.error)}</Alert>
          ) : null}
          <FormActions className="sm:justify-start">
            <Button size="sm" disabled={save.isPending} onClick={() => save.mutate({ description_md: draft.value!.text, description_base_hash: draft.value!.baseHash })}>
              {save.isPending ? "Saving…" : "Save"}
            </Button>
            <Button size="sm" variant="ghost" onClick={stop}>
              Cancel
            </Button>
          </FormActions>
        </div>
      ) : (
        <Markdown html={issue.description_html} />
      )}
    </Section>
  );
}

function Children({ issue }: { issue: IssueDetail }) {
  const children = issue.children ?? [];
  const done = children.filter((c) => c.status.category === "done").length;
  return (
    <Section
      title={
        <>
          Items in this epic
          <span className="text-sm font-normal text-muted-foreground">
            {done} of {children.length} done
          </span>
        </>
      }
    >
      {children.length ? (
        <ul className="flex flex-col divide-y rounded-lg border bg-card">
          {children.map((child) => (
            <li key={child.id} className="flex flex-wrap items-center gap-2 px-3 py-2 text-sm">
              <TypeIcon type={child.type} />
              <IssueLink issueKey={child.key} className="font-mono text-xs text-muted-foreground" />
              <IssueLink issueKey={child.key} className="min-w-0 flex-1 truncate">
                {child.title}
              </IssueLink>
              <StatusBadge status={child.status} />
            </li>
          ))}
        </ul>
      ) : (
        <p className="text-sm text-muted-foreground">No items yet. Choose this epic under More details when you create an item.</p>
      )}
    </Section>
  );
}

function useSprints(projectKey: string) {
  return useQuery({
    queryKey: ["project", projectKey, "sprints"],
    queryFn: () => apiGet<Sprint[]>(`/projects/${projectKey}/sprints`),
    staleTime: 60_000,
  });
}

function SprintSelect({
  projectKey,
  value,
  onChange,
  ...rest
}: {
  projectKey: string;
  value: string | null;
  onChange: (id: string | null) => void;
  id?: string;
  "aria-describedby"?: string;
  "aria-invalid"?: boolean;
}) {
  const sprints = useSprints(projectKey);
  const current = sprints.data?.find((s) => s.id === value);
  return (
    <ChoiceSelect {...rest} value={value ?? ""} onChoose={(id) => onChange(id || null)}>
      <option value="">Backlog (no sprint)</option>
      {current?.state === "completed" ? <option value={current.id}>{current.name} (completed)</option> : null}
      {(sprints.data ?? [])
        .filter((s) => s.state !== "completed")
        .map((s) => (
          <option key={s.id} value={s.id}>
            {s.name}
            {s.state === "active" ? " (active)" : ""}
          </option>
        ))}
    </ChoiceSelect>
  );
}

function SprintName({ projectKey, id }: { projectKey: string; id: string | null }) {
  const sprints = useSprints(projectKey);
  if (!id) return <span className="text-muted-foreground">Backlog</span>;
  return <span>{sprints.data?.find((s) => s.id === id)?.name ?? "…"}</span>;
}
