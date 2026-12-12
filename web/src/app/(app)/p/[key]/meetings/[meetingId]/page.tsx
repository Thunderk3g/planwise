"use client";

/**
 * One meeting: progress while it is worked on, then the minutes, decisions, the text of
 * what was said, and the tasks AI proposes. A person accepts, edits or drops each one.
 */
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import Link from "next/link";
import { useParams, useRouter } from "next/navigation";
import { useEffect, useState } from "react";

import { IssueLink, Markdown } from "@/components/issue/bits";
import { MeetingStatusBadge, STAGE_LABEL } from "@/components/meetings/bits";
import { ErrorState, Loading } from "@/components/page";
import { useProject } from "@/components/project/context";
import { activePeople, useMembers } from "@/components/project/data";
import { outlineKey, useOutline } from "@/components/project/planning";
import { Alert } from "@/components/ui/alert";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import { Dialog } from "@/components/ui/dialog";
import { Input, Select, Textarea } from "@/components/ui/input";
import { apiDelete, apiGet, apiPatch, apiPost, errorText } from "@/lib/api";
import { formatDate, formatDueDate } from "@/lib/format";
import { PRIORITIES } from "@/lib/issues";
import { clock, megabytes } from "@/lib/meeting-upload";
import type { Meeting, MeetingDetail, MeetingProposal, TaskList } from "@/lib/types";
import { cn } from "@/lib/utils";

type Person = { id: string; display_name: string };

export default function MeetingPage() {
  const { project, canWrite } = useProject();
  const params = useParams<{ meetingId: string }>();
  const router = useRouter();
  const queryClient = useQueryClient();
  const base = `/projects/${project.key}/meetings/${params.meetingId}`;
  const queryKey = ["project", project.key, "meetings", params.meetingId] as const;
  const listPath = `/p/${project.key}/meetings`;
  const [confirming, setConfirming] = useState(false);

  const query = useQuery({ queryKey, queryFn: () => apiGet<MeetingDetail>(base) });
  // While the meeting is being worked on, ask only for its status every few seconds: the
  // full meeting carries the whole transcript, far too much to fetch fifteen times a minute.
  const working = query.data?.status === "queued" || query.data?.status === "processing";
  const progress = useQuery({
    queryKey: [...queryKey, "status"],
    queryFn: () => apiGet<Meeting>(`${base}?view=status`),
    enabled: working,
    refetchInterval: working ? 4000 : false,
    staleTime: 0,
    gcTime: 0,
  });
  const latest = progress.data;
  useEffect(() => {
    if (!latest) return;
    if (latest.status === "queued" || latest.status === "processing") {
      // Still working: show the new stage and progress without fetching the rest again.
      queryClient.setQueryData<MeetingDetail>(queryKey, (old) => (old ? { ...old, ...latest } : old));
    } else {
      // Finished or failed: now the minutes and the proposals are worth fetching, once.
      void queryClient.invalidateQueries({ queryKey, exact: true });
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps -- queryKey is rebuilt on every render; base identifies it
  }, [latest, base, queryClient]);
  const members = useMembers(project.key);
  const outline = useOutline(project.key);

  const refresh = () => {
    void queryClient.invalidateQueries({ queryKey: ["project", project.key, "meetings"] });
  };
  const again = useMutation({ mutationFn: (path: "retry" | "finish") => apiPost(`${base}/${path}`), onSuccess: refresh });
  const remove = useMutation({
    mutationFn: () => apiDelete(base),
    onSuccess: () => {
      queryClient.removeQueries({ queryKey });
      refresh();
      router.push(listPath);
    },
  });

  if (query.isPending) return <Loading />;
  if (query.error && !query.data) return <ErrorState error={query.error} what="this meeting" />;
  const meeting = query.data;
  const people = activePeople(members.data);
  const taskLists = outline.data?.task_lists ?? [];
  const open = meeting.proposals.filter((p) => p.status === "proposed");
  const decided = meeting.proposals.filter((p) => p.status !== "proposed");
  const onProposal = (changed: MeetingProposal) => {
    queryClient.setQueryData<MeetingDetail>(queryKey, (current) =>
      current ? { ...current, proposals: current.proposals.map((p) => (p.id === changed.id ? changed : p)) } : current,
    );
    if (changed.status === "accepted") void queryClient.invalidateQueries({ queryKey: outlineKey(project.key) });
    void queryClient.invalidateQueries({ queryKey: ["project", project.key, "meetings"], exact: true });
  };

  return (
    <div className="flex flex-col gap-4">
      <div className="flex flex-wrap items-start justify-between gap-3">
        <div className="min-w-0">
          <p className="text-sm">
            <Link href={listPath} className="text-primary hover:underline">
              Meetings
            </Link>
          </p>
          <h2 className="flex flex-wrap items-center gap-2 text-xl font-semibold">
            {meeting.title} <MeetingStatusBadge meeting={meeting} />
          </h2>
          <p className="text-sm text-muted-foreground">
            {formatDueDate(meeting.held_on)}
            {meeting.duration_seconds ? `, ${clock(meeting.duration_seconds)} long` : ""}
            {meeting.created_by ? `, ${meeting.source === "upload" ? "uploaded" : "recorded"} by ${meeting.created_by.display_name}` : ""}
          </p>
        </div>
        {canWrite ? (
          <Button variant="outline" onClick={() => setConfirming(true)}>
            Delete meeting
          </Button>
        ) : null}
      </div>

      {again.error ? <Alert tone="danger">{errorText(again.error)}</Alert> : null}

      {meeting.status === "uploading" ? (
        <Alert tone="warn">
          <p>
            This recording was not finished. If it is still being recorded in another tab, leave it alone.
            {meeting.next_seq ? ` ${megabytes(meeting.size_bytes)} reached the server.` : " Nothing reached the server."}
          </p>
          {canWrite && meeting.next_seq ? (
            <Button className="mt-2" size="sm" disabled={again.isPending} onClick={() => again.mutate("finish")}>
              Write minutes from what was saved
            </Button>
          ) : null}
        </Alert>
      ) : null}

      {meeting.status === "queued" || meeting.status === "processing" ? (
        <Card>
          <CardContent className="flex flex-col gap-2 pt-4 sm:pt-5">
            <p className="font-medium" role="status">
              {meeting.status === "queued" ? "Waiting for its turn" : (STAGE_LABEL[meeting.stage] ?? "Working")}…
            </p>
            <div className="h-2 overflow-hidden rounded bg-muted" role="progressbar" aria-valuemin={0} aria-valuemax={100} aria-valuenow={meeting.progress}>
              <span className="block h-full bg-primary transition-[width] duration-500" style={{ width: `${Math.max(3, meeting.progress)}%` }} />
            </div>
            <p className="text-sm text-muted-foreground">
              An hour of meeting takes roughly five to ten minutes. You can close this page; the work carries on, and
              the result will be here.
            </p>
          </CardContent>
        </Card>
      ) : null}

      {meeting.status === "failed" ? (
        <Alert tone="danger">
          <p className="font-medium">The minutes could not be written{STAGE_LABEL[meeting.stage] ? ` (stopped while: ${STAGE_LABEL[meeting.stage].toLowerCase()})` : ""}.</p>
          <p className="mt-1">{meeting.error}</p>
          {canWrite ? (
            <Button className="mt-2" size="sm" variant="outline" disabled={again.isPending} onClick={() => again.mutate("retry")}>
              Try again
            </Button>
          ) : null}
          <p className="mt-2 text-muted-foreground">Trying again carries on from where it stopped; what already worked is not repeated or paid for twice.</p>
        </Alert>
      ) : null}

      {meeting.status === "ready" ? (
        <div className="grid items-start gap-4 lg:grid-cols-[minmax(0,1fr)_minmax(0,26rem)]">
          <div className="flex min-w-0 flex-col gap-4">
            <Card>
              <CardHeader>
                <CardTitle className="flex flex-wrap items-center gap-2">
                  Minutes <Badge>Written by AI</Badge>
                </CardTitle>
                <p className="text-sm text-muted-foreground">
                  Written from the recording by an AI service. It can mishear names, dates and numbers: check anything
                  important against the text below or the recording.
                </p>
              </CardHeader>
              <CardContent className="flex flex-col gap-4">
                {meeting.summary ? <p className="font-medium">{meeting.summary}</p> : null}
                <Markdown html={meeting.minutes_html} />
                {meeting.decisions.length ? (
                  <section>
                    <h3 className="mb-1 font-semibold">Decisions</h3>
                    <ul className="list-disc space-y-1 pl-5">
                      {meeting.decisions.map((decision, index) => (
                        <li key={index}>{decision}</li>
                      ))}
                    </ul>
                  </section>
                ) : null}
              </CardContent>
            </Card>
            <Recording meeting={meeting} audioUrl={`/api/v1${base}/audio`} />
          </div>

          <section aria-labelledby="proposals-heading" className="flex min-w-0 flex-col gap-3">
            <div>
              <h3 id="proposals-heading" className="text-base font-semibold">
                Proposed tasks {open.length ? <span className="font-normal text-muted-foreground">({open.length} to review)</span> : null}
              </h3>
              <p className="text-sm text-muted-foreground">
                Check each one, change what is wrong, then create it or drop it. The task is created in your name.
              </p>
            </div>
            {meeting.proposals.length === 0 ? <p className="rounded-lg border border-dashed bg-card px-4 py-6 text-center text-sm text-muted-foreground">No tasks were proposed from this meeting.</p> : null}
            {open.map((proposal) => (
              <ProposalCard key={proposal.id} proposal={proposal} base={base} people={people} taskLists={taskLists} canWrite={canWrite} onChanged={onProposal} />
            ))}
            {decided.length ? (
              <ul className="flex flex-col divide-y rounded-lg border bg-card text-sm">
                {decided.map((proposal) => (
                  <DecidedRow key={proposal.id} proposal={proposal} base={base} canWrite={canWrite} onChanged={onProposal} />
                ))}
              </ul>
            ) : null}
          </section>
        </div>
      ) : null}

      <Dialog
        open={confirming}
        onClose={() => setConfirming(false)}
        title="Delete this meeting?"
        description="The recording, the text of what was said, the minutes and the proposed tasks are deleted from this server now. Tasks already created from it stay. The text can remain in the server's database backups until those are replaced; recordings are never in backups."
      >
        {remove.error ? <Alert tone="danger">{errorText(remove.error)}</Alert> : null}
        <div className="flex justify-end gap-2">
          <Button variant="ghost" onClick={() => setConfirming(false)}>
            Cancel
          </Button>
          <Button variant="destructive" disabled={remove.isPending} onClick={() => remove.mutate()}>
            Delete meeting
          </Button>
        </div>
      </Dialog>
    </div>
  );
}

function Recording({ meeting, audioUrl }: { meeting: MeetingDetail; audioUrl: string }) {
  const corrected = Boolean(meeting.transcript_clean);
  const [raw, setRaw] = useState(false);
  const usage = meeting.usage;
  const tokens = (usage.ai_input_tokens ?? 0) + (usage.ai_output_tokens ?? 0);
  return (
    <Card>
      <CardHeader>
        <CardTitle>Recording and text</CardTitle>
      </CardHeader>
      <CardContent className="flex flex-col gap-3">
        {meeting.audio_available ? (
          <div>
            <audio controls preload="none" src={audioUrl} className="w-full" />
            {meeting.audio_delete_after ? (
              <p className="mt-1 text-sm text-muted-foreground">The recording is deleted on {formatDate(meeting.audio_delete_after)}. The minutes and text stay.</p>
            ) : null}
          </div>
        ) : (
          <p className="text-sm text-muted-foreground">The recording has been deleted, as set by the admin. The minutes and text stay.</p>
        )}
        <details className="rounded-md border">
          <summary className="cursor-pointer px-3 py-2 text-sm font-medium">What was said</summary>
          <div className="flex flex-col gap-2 border-t px-3 py-2">
            {corrected ? (
              <div className="flex flex-wrap items-center gap-2 text-sm">
                <Button size="sm" variant={raw ? "ghost" : "outline"} aria-pressed={!raw} onClick={() => setRaw(false)}>
                  Corrected by AI
                </Button>
                <Button size="sm" variant={raw ? "outline" : "ghost"} aria-pressed={raw} onClick={() => setRaw(true)}>
                  As first heard
                </Button>
              </div>
            ) : null}
            <p className="max-h-[32rem] overflow-y-auto text-sm leading-relaxed whitespace-pre-wrap">
              {corrected && !raw ? meeting.transcript_clean : meeting.transcript}
            </p>
          </div>
        </details>
        <p className="text-sm text-muted-foreground">
          Used: {Math.round((usage.speech_seconds ?? 0) / 60)} min of speech-to-text and {usage.ai_calls ?? 0} AI call
          {usage.ai_calls === 1 ? "" : "s"}
          {tokens ? ` (${tokens.toLocaleString()} tokens)` : ""}.
        </p>
      </CardContent>
    </Card>
  );
}

function ProposalCard({
  proposal,
  base,
  people,
  taskLists,
  canWrite,
  onChanged,
}: {
  proposal: MeetingProposal;
  base: string;
  people: Person[];
  taskLists: TaskList[];
  canWrite: boolean;
  onChanged: (p: MeetingProposal) => void;
}) {
  const path = `${base}/proposals/${proposal.id}`;
  const [form, setForm] = useState({
    title: proposal.title,
    description: proposal.description,
    assignee_id: proposal.assignee?.id ?? "",
    due_date: proposal.due_date ?? "",
    task_list_id: proposal.task_list_id ?? "",
    priority: proposal.priority,
  });
  const body = () => ({
    title: form.title.trim(),
    description: form.description,
    assignee_id: form.assignee_id || null,
    due_date: form.due_date || null,
    task_list_id: form.task_list_id || null,
    priority: form.priority,
  });
  // Accepting saves the edits first, so the task is created from what is on screen.
  const accept = useMutation({
    mutationFn: async () => {
      await apiPatch<MeetingProposal>(path, body());
      return apiPost<MeetingProposal>(`${path}/accept`);
    },
    onSuccess: onChanged,
  });
  const drop = useMutation({ mutationFn: () => apiPost<MeetingProposal>(`${path}/drop`), onSuccess: onChanged });
  const set = <K extends keyof typeof form>(name: K, value: (typeof form)[K]) => setForm((prev) => ({ ...prev, [name]: value }));
  const failure = accept.error ?? drop.error;
  const label = "text-xs font-medium text-muted-foreground";
  // People who have left the project can't be given a task, but keep whoever the server matched.
  const owners = proposal.assignee && !people.some((p) => p.id === proposal.assignee?.id) ? [...people, proposal.assignee] : people;

  return (
    <Card>
      <CardContent className="flex flex-col gap-2 pt-4">
        <label className="flex flex-col gap-1">
          <span className={label}>Task</span>
          <Input value={form.title} maxLength={255} disabled={!canWrite} onChange={(e) => set("title", e.target.value)} />
        </label>
        <div className="grid grid-cols-2 gap-2">
          <label className="flex flex-col gap-1">
            <span className={label}>Owner</span>
            <Select value={form.assignee_id} disabled={!canWrite} onChange={(e) => set("assignee_id", e.target.value)}>
              <option value="">Unassigned</option>
              {owners.map((person) => (
                <option key={person.id} value={person.id}>
                  {person.display_name}
                </option>
              ))}
            </Select>
          </label>
          <label className="flex flex-col gap-1">
            <span className={label}>Due</span>
            <Input type="date" value={form.due_date} disabled={!canWrite} onChange={(e) => set("due_date", e.target.value)} />
          </label>
          <label className="flex flex-col gap-1">
            <span className={label}>Task list</span>
            <Select value={form.task_list_id} disabled={!canWrite} onChange={(e) => set("task_list_id", e.target.value)}>
              <option value="">None</option>
              {taskLists.map((list) => (
                <option key={list.id} value={list.id}>
                  {list.name}
                </option>
              ))}
            </Select>
          </label>
          <label className="flex flex-col gap-1">
            <span className={label}>Priority</span>
            <Select value={form.priority} disabled={!canWrite} onChange={(e) => set("priority", Number(e.target.value))}>
              {PRIORITIES.map((p) => (
                <option key={p.value} value={p.value}>
                  {p.label}
                </option>
              ))}
            </Select>
          </label>
        </div>
        {(!form.assignee_id && proposal.assignee_spoken) || (!form.due_date && proposal.due_spoken) ? (
          <p className="text-sm text-muted-foreground">
            Said in the meeting:{" "}
            {[!form.assignee_id && proposal.assignee_spoken ? `owner “${proposal.assignee_spoken}”` : "", !form.due_date && proposal.due_spoken ? `due “${proposal.due_spoken}”` : ""]
              .filter(Boolean)
              .join(", ")}
            . Planwise could not match this, so choose it yourself.
          </p>
        ) : null}
        <label className="flex flex-col gap-1">
          <span className={label}>Description</span>
          <Textarea value={form.description} rows={3} className="min-h-16" disabled={!canWrite} onChange={(e) => set("description", e.target.value)} />
        </label>
        {proposal.quote ? (
          <blockquote className="border-l-2 pl-3 text-sm text-muted-foreground">
            <span className="sr-only">From the meeting: </span>
            {proposal.quote}
          </blockquote>
        ) : null}
        {failure ? <Alert tone="danger">{errorText(failure)}</Alert> : null}
        {canWrite ? (
          <div className="flex justify-end gap-2">
            <Button size="sm" variant="ghost" disabled={drop.isPending || accept.isPending} onClick={() => drop.mutate()}>
              Drop
            </Button>
            <Button size="sm" disabled={accept.isPending || drop.isPending || !form.title.trim()} onClick={() => accept.mutate()}>
              {accept.isPending ? "Creating…" : "Create task"}
            </Button>
          </div>
        ) : null}
      </CardContent>
    </Card>
  );
}

function DecidedRow({
  proposal,
  base,
  canWrite,
  onChanged,
}: {
  proposal: MeetingProposal;
  base: string;
  canWrite: boolean;
  onChanged: (p: MeetingProposal) => void;
}) {
  const restore = useMutation({
    mutationFn: () => apiPost<MeetingProposal>(`${base}/proposals/${proposal.id}/restore`),
    onSuccess: onChanged,
  });
  const accepted = proposal.status === "accepted";
  return (
    <li className="flex flex-wrap items-center gap-2 px-3 py-2">
      <Badge tone={accepted ? "done" : "neutral"}>{accepted ? "Created" : "Dropped"}</Badge>
      {accepted && proposal.issue_key ? <IssueLink issueKey={proposal.issue_key} className="font-mono text-muted-foreground" /> : null}
      <span className={cn("min-w-0 flex-1", !accepted && "text-muted-foreground line-through")}>
        {accepted && proposal.issue_key ? <IssueLink issueKey={proposal.issue_key}>{proposal.title}</IssueLink> : proposal.title}
      </span>
      {!accepted && canWrite ? (
        <Button size="sm" variant="ghost" disabled={restore.isPending} onClick={() => restore.mutate()}>
          Restore
        </Button>
      ) : null}
      {restore.error ? <span className="w-full text-danger">{errorText(restore.error)}</span> : null}
    </li>
  );
}
