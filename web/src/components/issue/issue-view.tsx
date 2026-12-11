"use client";

import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import Link from "next/link";
import { useState, type ReactNode } from "react";

import { ChoiceSelect, SavedDateInput } from "@/components/commit-inputs";
import { Attachments } from "@/components/issue/attachments";
import { Comments } from "@/components/issue/comments";
import { History } from "@/components/issue/history";
import { DependenciesPanel, FollowButton, PlanningDetails, SubtasksPanel, TimePanel } from "@/components/issue/planning-panels";
import { useUploader } from "@/components/issue/uploads";
import { DueDate, IssueLink, LabelChip, Markdown, Person, PriorityIcon, RepeatIcon, StatusBadge, TypeIcon } from "@/components/issue/bits";
import {
  EpicSelect,
  LabelPicker,
  PersonSelect,
  PrioritySelect,
  StatusSelect,
  TypeSelect,
} from "@/components/issue/fields";
import { MarkdownEditor } from "@/components/markdown-editor";
import { TicketPanel } from "@/components/tickets/ticket-panel";
import { ErrorState, Loading } from "@/components/page";
import { activePeople, useLabels, useMembers, useStatuses } from "@/components/project/data";
import { useMe } from "@/components/session";
import { Alert } from "@/components/ui/alert";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Dialog } from "@/components/ui/dialog";
import { Input } from "@/components/ui/input";
import { ApiError, apiDelete, apiGet, apiPatch, apiPost, errorText, fieldErrors } from "@/lib/api";
import { markProjectStale, progressChanged, refreshProgress } from "@/lib/progress";
import { useDraft } from "@/lib/drafts";
import { formatDate, formatDateTime, formatDueDate } from "@/lib/format";
import { PRIORITY_LABEL, TYPE_LABEL } from "@/lib/issues";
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

  const patch = useMutation({
    // One change to an item at a time, in the order they were made: two saves in flight
    // could answer out of order and leave the older state on screen.
    scope: { id: `issue:${issueKey}` },
    mutationFn: (changes: Record<string, unknown>) => apiPatch<IssueDetail>(`/issues/${issueKey}`, changes),
    onMutate: () => setError(null),
    onSuccess: setIssue,
    onError: (err) => setError(errorText(err)),
  });

  if (issueQuery.isPending) return <Loading />;
  if (issueQuery.error) return <ErrorState error={issueQuery.error} what={issueKey.toUpperCase()} />;
  if (!issue) return null;

  const project = projectQuery.data;
  const role = issue.role ?? project?.role ?? null;
  const archived = project?.is_archived ?? false;
  const hidden = !!issue.deleted_at;
  const canWrite = (role === "member" || role === "admin") && !archived && !hidden;
  const isAdmin = role === "admin";
  const people = activePeople(members.data);
  const reload = () => void queryClient.invalidateQueries({ queryKey: issueQueryKey(issueKey) });
  const tabs = [
    { id: "comments", label: issue.ticket ? "Conversation" : "Comments", content: <Comments issue={issue} canWrite={canWrite} people={people} /> },
    {
      id: "time",
      label: `Time${issue.logged_hours ? ` (${issue.logged_hours} h)` : ""}`,
      content: <TimePanel issue={issue} canWrite={canWrite} isAdmin={isAdmin} onChanged={reload} />,
    },
    { id: "history", label: "History", content: <History issueKey={issue.key} version={issue.updated_at} /> },
  ];

  return (
    <div className="flex flex-col gap-4">
      <nav aria-label="Breadcrumb" className="text-sm text-muted-foreground">
        <Link href={`/p/${issue.project.key}`} className="hover:underline">
          {issue.project.name}
        </Link>
        {issue.parent ? (
          <>
            {" / "}
            <IssueLink issueKey={issue.parent.key}>{issue.parent.key}</IssueLink>
          </>
        ) : null}
        {issue.task_list ? (
          <>
            {" / "}
            <Link href={`/p/${issue.project.key}/tasks`} className="hover:underline">
              {issue.task_list.phase ? `${issue.task_list.phase.name} / ` : ""}
              {issue.task_list.name}
            </Link>
          </>
        ) : null}
        {issue.parent_task ? (
          <>
            {" / "}
            <IssueLink issueKey={issue.parent_task.key}>{`${issue.parent_task.key} ${issue.parent_task.title}`}</IssueLink>
          </>
        ) : null}
        {" / "}
        <span>{issue.key}</span>
      </nav>
      {hidden ? (
        <HiddenBanner issue={issue} isAdmin={isAdmin && !archived} onRestored={setIssue} />
      ) : null}
      {archived ? <Alert tone="warn">This project is archived, so this item can&apos;t be changed.</Alert> : null}
      {role === "viewer" ? <Badge className="self-start">View only</Badge> : null}
      {error ? <Alert tone="danger">{error}</Alert> : null}
      {issue.next_occurrence ? <NextCopy next={issue.next_occurrence} /> : null}
      <div className="grid gap-6 lg:grid-cols-[minmax(0,1fr)_18rem]">
        <div className="flex min-w-0 flex-col gap-6">
          <TitleEditor issue={issue} canWrite={canWrite} onSaved={setIssue} />
          {hidden ? null : <FollowButton issue={issue} canWrite={canWrite} onSaved={setIssue} />}
          <DescriptionEditor issue={issue} canWrite={canWrite} people={people} onSaved={setIssue} onUpload={uploader} />
          <Attachments issue={issue} canWrite={canWrite} isAdmin={isAdmin} />
          {issue.children ? <Children issue={issue} /> : null}
          <SubtasksPanel issue={issue} canWrite={canWrite} onChanged={reload} />
          <DependenciesPanel issue={issue} canWrite={canWrite} onSaved={setIssue} />
          <ActivityTabs tabs={tabs} />
        </div>
        <div className="flex flex-col gap-4 lg:self-start">
          {issue.ticket ? (
            <TicketPanel
              issueKey={issue.key}
              projectKey={issue.project.key}
              ticket={issue.ticket}
              category={issue.status.category}
              canWrite={canWrite}
              onChanged={(ticket) =>
                queryClient.setQueryData<IssueDetail>(issueQueryKey(issueKey), (old) => (old ? { ...old, ticket } : old))
              }
              onTimeLogged={reload}
            />
          ) : null}
          <aside className="flex flex-col gap-4 rounded-lg border p-4" aria-label="Details">
            <Detail label="Status">
              {canWrite && statuses.data ? (
                <StatusSelect statuses={statuses.data} value={issue.status.id} onChange={(id) => patch.mutate({ status_id: id })} />
              ) : (
                <StatusBadge status={issue.status} />
              )}
            </Detail>
            <Detail label="Assignee">
              {canWrite ? (
                <PersonSelect people={people} current={issue.assignee} value={issue.assignee?.id ?? null} onChange={(id) => patch.mutate({ assignee_id: id })} />
              ) : (
                <Person person={issue.assignee} />
              )}
            </Detail>
            <Detail label="Priority">
              {canWrite ? (
                <PrioritySelect value={issue.priority} onChange={(priority) => patch.mutate({ priority })} />
              ) : (
                <span>
                  <PriorityIcon priority={issue.priority} /> {PRIORITY_LABEL[issue.priority]}
                </span>
              )}
            </Detail>
            <Detail label="Due date">
              {canWrite ? (
                <SavedDateInput value={issue.due_date} onSave={(due) => patch.mutate({ due_date: due })} />
              ) : issue.due_date ? (
                <DueDate due={issue.due_date} category={issue.status.category} />
              ) : (
                <span className="text-muted-foreground">None</span>
              )}
            </Detail>
            <PlanningDetails issue={issue} canWrite={canWrite} patch={(changes) => patch.mutate(changes)} Detail={Detail} />
            <Detail label="Labels" group>
              {canWrite ? (
                <LabelPicker labels={labels.data ?? []} value={issue.labels.map((l) => l.id)} onChange={(ids) => patch.mutate({ label_ids: ids })} />
              ) : issue.labels.length ? (
                <div className="flex flex-wrap gap-1">{issue.labels.map((l) => <LabelChip key={l.id} label={l} />)}</div>
              ) : (
                <span className="text-muted-foreground">None</span>
              )}
            </Detail>
            <Detail label="Type">
              {canWrite ? (
                <TypeSelect value={issue.type} onChange={(type) => patch.mutate({ type })} />
              ) : (
                <span>
                  <TypeIcon type={issue.type} /> {TYPE_LABEL[issue.type]}
                </span>
              )}
            </Detail>
            {issue.type !== "epic" ? (
              <Detail label="Epic">
                {canWrite ? (
                  <EpicSelect projectKey={issue.project.key} value={issue.parent?.id ?? null} excludeId={issue.id} onChange={(id) => patch.mutate({ parent_id: id })} />
                ) : issue.parent ? (
                  <IssueLink issueKey={issue.parent.key}>{`${issue.parent.key} ${issue.parent.title}`}</IssueLink>
                ) : (
                  <span className="text-muted-foreground">None</span>
                )}
              </Detail>
            ) : null}
            {project?.sprints_enabled ? (
              <Detail label="Sprint">
                {canWrite ? (
                  <SprintSelect projectKey={issue.project.key} value={issue.sprint_id} onChange={(id) => patch.mutate({ sprint_id: id })} />
                ) : (
                  <SprintName projectKey={issue.project.key} id={issue.sprint_id} />
                )}
              </Detail>
            ) : null}
            {project?.story_points_enabled ? (
              <Detail label="Story points">
                {canWrite ? (
                  <Input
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
                ) : (
                  <span>{issue.story_points ?? "None"}</span>
                )}
              </Detail>
            ) : null}
            <div className="flex flex-col gap-1 border-t pt-3 text-sm text-muted-foreground">
              <span>Reported by {issue.reporter?.display_name ?? "someone"}</span>
              <span>Created {formatDateTime(issue.created_at)}</span>
              <span>Updated {formatDateTime(issue.updated_at)}</span>
            </div>
            {isAdmin && !hidden && !archived ? <DeleteIssue issue={issue} onDeleted={setIssue} /> : null}
          </aside>
        </div>
      </div>
    </div>
  );
}

/** A labelled detail. Single controls sit inside a <label>; compound ones in a named group. */
function Detail({ label, children, group = false }: { label: string; children: ReactNode; group?: boolean }) {
  const caption = <span className="text-xs font-medium text-muted-foreground">{label}</span>;
  if (group) {
    return (
      <div role="group" aria-label={label} className="flex flex-col gap-1">
        {caption}
        <div className="text-sm">{children}</div>
      </div>
    );
  }
  return (
    <label className="flex flex-col gap-1">
      {caption}
      <div className="text-sm">{children}</div>
    </label>
  );
}

/** A finished repeating item: say where its next copy went (B-01). */
function NextCopy({ next }: { next: NonNullable<IssueDetail["next_occurrence"]> }) {
  return (
    <Alert tone="info">
      This item repeats, so finishing it created the next copy: <IssueLink issueKey={next.key} /> in {next.status}
      {next.due_date ? `, due ${formatDueDate(next.due_date)}` : ""}. To stop the repeats, open that copy and set Repeat to
      &quot;Does not repeat&quot;.
    </Alert>
  );
}

function HiddenBanner({ issue, isAdmin, onRestored }: { issue: IssueDetail; isAdmin: boolean; onRestored: (i: IssueDetail) => void }) {
  const restore = useMutation({
    mutationFn: () => apiPost<IssueDetail>(`/issues/${issue.key}/restore`),
    onSuccess: onRestored,
  });
  return (
    <Alert tone="warn" className="flex flex-wrap items-center justify-between gap-2">
      <span>
        Deleted by {issue.deleted_by?.display_name ?? "someone"} on {formatDate(issue.deleted_at)}.
      </span>
      {isAdmin ? (
        <Button size="sm" variant="outline" disabled={restore.isPending} onClick={() => restore.mutate()}>
          Restore
        </Button>
      ) : null}
      {restore.error ? <span className="text-danger">{errorText(restore.error)}</span> : null}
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
    },
  });
  return (
    <>
      <Button variant="ghost" className="justify-start text-danger" onClick={() => setConfirming(true)}>
        Delete…
      </Button>
      <Dialog open={confirming} onClose={() => setConfirming(false)} title={`Delete ${issue.key}?`} description="It disappears from boards and lists. Project admins can restore it later; its history is kept.">
        {remove.error ? <Alert tone="danger">{errorText(remove.error)}</Alert> : null}
        <div className="flex justify-end gap-2">
          <Button variant="ghost" onClick={() => setConfirming(false)}>
            Cancel
          </Button>
          <Button variant="destructive" disabled={remove.isPending} onClick={() => remove.mutate()}>
            Delete
          </Button>
        </div>
      </Dialog>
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

  if (!editing) {
    return (
      <div className="flex items-start gap-2">
        <TypeIcon type={issue.type} className="mt-1.5" />
        <h1 className="min-w-0 flex-1 text-2xl font-bold tracking-tight break-words">
          <span className="mr-2 font-mono text-base text-muted-foreground">{issue.key}</span>
          {issue.title}
          <RepeatIcon recurrence={issue.recurrence} className="ml-2 align-middle" />
        </h1>
        {canWrite ? (
          <Button variant="ghost" size="sm" onClick={() => draft.setValue({ text: issue.title, base: issue.title })}>
            Edit title
          </Button>
        ) : null}
      </div>
    );
  }
  const value = draft.value!;
  return (
    <form
      className="flex flex-col gap-2"
      onSubmit={(e) => {
        e.preventDefault();
        save.mutate({ title: value.text, title_base: value.base });
      }}
    >
      <label htmlFor="title-input" className="text-sm font-medium">
        Title
      </label>
      <Input id="title-input" value={value.text} maxLength={255} autoFocus onChange={(e) => draft.setValue({ ...value, text: e.target.value })} />
      {errors.title ? <p className="text-sm text-danger">{errors.title}</p> : null}
      {conflict !== null ? (
        <Alert tone="warn">
          Someone else changed the title to “{conflict}” while you were editing. Your text is kept above.
          <div className="mt-2 flex gap-2">
            <Button size="sm" onClick={() => save.mutate({ title: value.text, title_base: conflict })}>
              Save mine anyway
            </Button>
            <Button
              size="sm"
              variant="outline"
              onClick={() => {
                draft.clear();
                draft.reset(null);
                setConflict(null);
              }}
            >
              Use theirs
            </Button>
          </div>
        </Alert>
      ) : save.error && !conflictOf(save.error) && !errors.title ? (
        <Alert tone="danger">{errorText(save.error)}</Alert>
      ) : null}
      <div className="flex gap-2">
        <Button type="submit" size="sm" disabled={save.isPending}>
          Save
        </Button>
        <Button
          size="sm"
          variant="ghost"
          onClick={() => {
            draft.clear();
            draft.reset(null);
            setConflict(null);
          }}
        >
          Cancel
        </Button>
      </div>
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

  return (
    <section aria-labelledby="description-heading" className="flex flex-col gap-2">
      <div className="flex items-center justify-between">
        <h2 id="description-heading" className="text-lg font-semibold">
          Description
        </h2>
        {canWrite && !editing ? (
          <span className="flex gap-1">
            {canDraft ? (
              <Button variant="ghost" size="sm" disabled={aiDraft.isPending} title="Sends this task's title and description to the AI service." onClick={() => aiDraft.mutate()}>
                {aiDraft.isPending ? "Drafting…" : "Draft with AI"}
              </Button>
            ) : null}
            <Button variant="ghost" size="sm" onClick={() => draft.setValue({ text: issue.description_md, baseHash: issue.description_hash })}>
              Edit
            </Button>
          </span>
        ) : null}
      </div>
      {aiDraft.error && !editing ? <Alert tone="danger">{errorText(aiDraft.error)}</Alert> : null}
      {editing ? (
        <div className="flex flex-col gap-2">
          {fromAi ? (
            <Alert tone="info">This draft was written by AI. Read it and change what is wrong; nothing is saved until you press Save. Cancel keeps the description as it was.</Alert>
          ) : draft.restored ? (
            <Alert tone="info">We kept the changes you hadn&apos;t saved.</Alert>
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
            <Alert tone="warn">
              <p>Someone else changed the description while you were editing. Your text is kept in the editor; theirs is below.</p>
              <div className={cn("mt-2 max-h-64 overflow-y-auto rounded border bg-background p-2 text-sm whitespace-pre-wrap")}>{theirs.text || "(empty)"}</div>
              <div className="mt-2 flex flex-wrap gap-2">
                <Button size="sm" onClick={() => save.mutate({ description_md: draft.value!.text, description_base_hash: theirs.hash })}>
                  Save mine anyway
                </Button>
                <Button
                  size="sm"
                  variant="outline"
                  onClick={() => {
                    draft.clear();
                    draft.reset(null);
                    setFromAi(false);
                    setTheirs(null);
                  }}
                >
                  Use theirs
                </Button>
              </div>
            </Alert>
          ) : save.error && !conflictOf(save.error) ? (
            <Alert tone="danger">{errorText(save.error)}</Alert>
          ) : null}
          <div className="flex gap-2">
            <Button size="sm" disabled={save.isPending} onClick={() => save.mutate({ description_md: draft.value!.text, description_base_hash: draft.value!.baseHash })}>
              {save.isPending ? "Saving…" : "Save"}
            </Button>
            <Button
              size="sm"
              variant="ghost"
              onClick={() => {
                draft.clear();
                draft.reset(null);
                setFromAi(false);
                setTheirs(null);
              }}
            >
              Cancel
            </Button>
          </div>
        </div>
      ) : (
        <Markdown html={issue.description_html} />
      )}
    </section>
  );
}

function Children({ issue }: { issue: IssueDetail }) {
  const children = issue.children ?? [];
  const done = children.filter((c) => c.status.category === "done").length;
  return (
    <section aria-labelledby="children-heading" className="flex flex-col gap-2">
      <h2 id="children-heading" className="text-lg font-semibold">
        Items in this epic{" "}
        <span className="text-sm font-normal text-muted-foreground">
          ({done} of {children.length} done)
        </span>
      </h2>
      {children.length ? (
        <ul className="flex flex-col divide-y rounded-md border">
          {children.map((child) => (
            <li key={child.id} className="flex flex-wrap items-center gap-2 px-3 py-2 text-sm">
              <TypeIcon type={child.type} />
              <IssueLink issueKey={child.key} className="font-mono text-muted-foreground" />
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
    </section>
  );
}

function ActivityTabs({ tabs }: { tabs: { id: string; label: string; content: ReactNode }[] }) {
  const [current, setCurrent] = useState(tabs[0]?.id);
  const active = tabs.find((t) => t.id === current) ?? tabs[0];
  return (
    <section className="flex flex-col gap-3" aria-label="Activity">
      <div role="tablist" className="flex gap-1 border-b">
        {tabs.map((tab) => (
          <button
            key={tab.id}
            type="button"
            role="tab"
            aria-selected={tab.id === active.id}
            onClick={() => setCurrent(tab.id)}
            className={cn(
              "border-b-2 border-transparent px-3 py-2 text-sm text-muted-foreground",
              tab.id === active.id && "border-primary font-medium text-foreground",
            )}
          >
            {tab.label}
          </button>
        ))}
      </div>
      <div role="tabpanel">{active.content}</div>
    </section>
  );
}

function useSprints(projectKey: string) {
  return useQuery({
    queryKey: ["project", projectKey, "sprints"],
    queryFn: () => apiGet<Sprint[]>(`/projects/${projectKey}/sprints`),
    staleTime: 60_000,
  });
}

function SprintSelect({ projectKey, value, onChange }: { projectKey: string; value: string | null; onChange: (id: string | null) => void }) {
  const sprints = useSprints(projectKey);
  const current = sprints.data?.find((s) => s.id === value);
  return (
    <ChoiceSelect value={value ?? ""} onChoose={(id) => onChange(id || null)}>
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
