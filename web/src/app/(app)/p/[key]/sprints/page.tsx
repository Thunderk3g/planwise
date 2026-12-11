"use client";

import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { ArrowRightIcon, CircleCheckBigIcon, PlayIcon, PlusIcon, TimerIcon, Trash2Icon } from "lucide-react";
import Link from "next/link";
import { useState } from "react";

import { useConfirm } from "@/components/confirm-dialog";
import { Field, FormActions } from "@/components/form";
import { Modal } from "@/components/modal";
import { CardSkeleton, EmptyState, ErrorState } from "@/components/page";
import { useProject } from "@/components/project/context";
import { Alert, AlertActions } from "@/components/ui/alert";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Card, CardAction, CardContent, CardDescription, CardHeader, CardTitle } from "@/components/ui/card";
import { Input } from "@/components/ui/input";
import { NativeSelect } from "@/components/ui/native-select";
import { Progress } from "@/components/ui/progress";
import { Textarea } from "@/components/ui/textarea";
import { apiDelete, apiGet, apiPost, errorText, fieldErrors } from "@/lib/api";
import { notify } from "@/lib/notify";
import { formatDueDate } from "@/lib/format";
import type { Sprint } from "@/lib/types";

const STATE = { active: { label: "Active", tone: "in_progress" }, planned: { label: "Planned", tone: "todo" }, completed: { label: "Completed", tone: "done" } } as const;

export default function SprintsPage() {
  const { project, isAdmin } = useProject();
  const queryClient = useQueryClient();
  const key = ["project", project.key, "sprints"];
  const sprints = useQuery({ queryKey: key, queryFn: () => apiGet<Sprint[]>(`/projects/${project.key}/sprints`) });
  const refresh = () => {
    void queryClient.invalidateQueries({ queryKey: key });
    void queryClient.invalidateQueries({ queryKey: ["board", project.key] });
  };
  const [creating, setCreating] = useState(false);
  const [completing, setCompleting] = useState<Sprint | null>(null);
  const confirm = useConfirm();
  const start = useMutation({
    mutationFn: (id: string) => apiPost(`/projects/${project.key}/sprints/${id}/start`),
    onSuccess: () => {
      refresh();
      notify.success("Sprint started.");
    },
  });
  const remove = useMutation({
    mutationFn: (id: string) => apiDelete(`/projects/${project.key}/sprints/${id}`),
    onSuccess: () => {
      refresh();
      notify.success("Sprint deleted.");
    },
  });
  const canManage = isAdmin && !project.is_archived;

  if (!project.sprints_enabled) {
    return (
      <Alert variant="info">
        Sprints are turned off for this project.{isAdmin ? " You can turn them on in the project's settings." : " A project admin can turn them on."}
        {isAdmin ? (
          <AlertActions>
            <Button asChild size="sm" variant="outline">
              <Link href={`/p/${project.key}/settings`}>Open settings</Link>
            </Button>
          </AlertActions>
        ) : null}
      </Alert>
    );
  }
  if (sprints.isPending) {
    return (
      <div className="flex flex-col gap-4">
        <CardSkeleton lines={2} />
        <CardSkeleton lines={2} />
      </div>
    );
  }
  if (sprints.error) return <ErrorState error={sprints.error} onRetry={() => void sprints.refetch()} />;
  const planned = sprints.data.filter((s) => s.state === "planned");
  const error = start.error ?? remove.error;

  return (
    <div className="flex min-w-0 flex-col gap-4">
      <div className="flex flex-wrap items-start justify-between gap-x-4 gap-y-2">
        <p className="max-w-prose text-sm text-muted-foreground">
          A sprint is a set of items the team plans to finish in a fixed time, usually one or two weeks. Put an item in a
          sprint with the Sprint field on the item&apos;s page. The board shows the active sprint.
        </p>
        {canManage ? (
          <Button onClick={() => setCreating(true)}>
            <PlusIcon aria-hidden />
            New sprint
          </Button>
        ) : null}
      </div>
      {error ? <Alert variant="destructive">{errorText(error)}</Alert> : null}
      {sprints.data.length === 0 ? (
        <EmptyState
          icon={<TimerIcon />}
          title="No sprints yet"
          action={
            canManage ? (
              <Button variant="outline" onClick={() => setCreating(true)}>
                <PlusIcon aria-hidden />
                Plan the first sprint
              </Button>
            ) : null
          }
        >
          {canManage ? "Create a sprint, add items to it, then start it." : "A project admin can create the first sprint."}
        </EmptyState>
      ) : (
        sprints.data.map((sprint) => {
          const percent = Math.round((sprint.done_count / Math.max(sprint.issue_count, 1)) * 100);
          return (
            <Card key={sprint.id}>
              <CardHeader>
                <CardTitle className="flex flex-wrap items-center gap-x-2 gap-y-1">
                  <span className="min-w-0 break-words">{sprint.name}</span>
                  <Badge variant={STATE[sprint.state].tone}>{STATE[sprint.state].label}</Badge>
                </CardTitle>
                <CardDescription>
                  {sprint.start_date ? formatDueDate(sprint.start_date) : "No start date"} – {sprint.end_date ? formatDueDate(sprint.end_date) : "no end date"}
                </CardDescription>
                <CardAction>
                  <Button asChild variant="ghost" size="sm" className="-my-1 -mr-2 text-primary hover:text-primary">
                    <Link href={`/p/${project.key}/list?sprint=${sprint.id}`} aria-label={`See items in ${sprint.name}`}>
                      See items
                      <ArrowRightIcon aria-hidden />
                    </Link>
                  </Button>
                </CardAction>
              </CardHeader>
              <CardContent className="flex flex-col gap-3">
                {sprint.goal ? <p className="text-sm break-words">{sprint.goal}</p> : null}
                <div className="flex flex-wrap items-center gap-x-3 gap-y-1 text-sm">
                  <Progress value={percent} aria-label={`${sprint.done_count} of ${sprint.issue_count} items done`} className="w-40 max-w-full" />
                  <span>
                    {sprint.done_count} of {sprint.issue_count} done{project.story_points_enabled ? ` · ${sprint.points} points` : ""}
                  </span>
                </div>
                {canManage && sprint.state !== "completed" ? (
                  <div className="flex flex-wrap gap-2">
                    {sprint.state === "planned" ? (
                      <>
                        <Button size="sm" variant="outline" disabled={start.isPending} aria-label={`Start sprint ${sprint.name}`} onClick={() => start.mutate(sprint.id)}>
                          <PlayIcon aria-hidden />
                          Start sprint
                        </Button>
                        <Button
                          size="sm"
                          variant="ghost"
                          className="text-destructive hover:text-destructive"
                          disabled={remove.isPending}
                          aria-label={`Delete sprint ${sprint.name}`}
                          onClick={async () => {
                            if (await confirm({ title: `Delete the sprint “${sprint.name}”?`, description: "Its items are kept: they go back to the backlog, with no sprint. This cannot be undone.", confirmLabel: "Delete sprint", destructive: true })) remove.mutate(sprint.id);
                          }}
                        >
                          <Trash2Icon aria-hidden />
                          Delete
                        </Button>
                      </>
                    ) : null}
                    {sprint.state === "active" ? (
                      <Button size="sm" variant="outline" aria-label={`Complete sprint ${sprint.name}`} onClick={() => setCompleting(sprint)}>
                        <CircleCheckBigIcon aria-hidden />
                        Complete sprint
                      </Button>
                    ) : null}
                  </div>
                ) : null}
              </CardContent>
            </Card>
          );
        })
      )}
      {creating ? <CreateSprint onClose={() => setCreating(false)} onDone={refresh} /> : null}
      {completing ? <CompleteSprint sprint={completing} planned={planned} onClose={() => setCompleting(null)} onDone={refresh} /> : null}
    </div>
  );
}

function CreateSprint({ onClose, onDone }: { onClose: () => void; onDone: () => void }) {
  const { project } = useProject();
  const [form, setForm] = useState({ name: "", goal: "", start_date: "", end_date: "" });
  const create = useMutation({
    mutationFn: () => apiPost(`/projects/${project.key}/sprints`, { ...form, start_date: form.start_date || null, end_date: form.end_date || null }),
    onSuccess: () => {
      onDone();
      onClose();
      notify.success("Sprint created.");
    },
  });
  const errors = fieldErrors(create.error);
  return (
    <Modal open onClose={onClose} title="New sprint" description="The sprint starts as Planned. Add items to it, then start it when the team is ready.">
      <form className="flex flex-col gap-4" onSubmit={(e) => { e.preventDefault(); create.mutate(); }}>
        <Field label="Name" hint="For example: Sprint 12" error={errors.name}>{(p) => <Input {...p} value={form.name} onChange={(e) => setForm({ ...form, name: e.target.value })} required autoFocus />}</Field>
        <Field label="Goal" optional hint="What the team wants to have finished by the end." error={errors.goal}>{(p) => <Textarea {...p} value={form.goal} onChange={(e) => setForm({ ...form, goal: e.target.value })} />}</Field>
        <div className="grid gap-4 sm:grid-cols-2">
          <Field label="Start date" optional error={errors.start_date}>{(p) => <Input {...p} type="date" value={form.start_date} onChange={(e) => setForm({ ...form, start_date: e.target.value })} />}</Field>
          <Field label="End date" optional error={errors.end_date}>{(p) => <Input {...p} type="date" value={form.end_date} onChange={(e) => setForm({ ...form, end_date: e.target.value })} />}</Field>
        </div>
        {create.error && !Object.keys(errors).length ? <Alert variant="destructive">{errorText(create.error)}</Alert> : null}
        <FormActions>
          <Button variant="ghost" onClick={onClose}>Cancel</Button>
          <Button type="submit" disabled={create.isPending}>{create.isPending ? "Creating…" : "Create sprint"}</Button>
        </FormActions>
      </form>
    </Modal>
  );
}

function CompleteSprint({ sprint, planned, onClose, onDone }: { sprint: Sprint; planned: Sprint[]; onClose: () => void; onDone: () => void }) {
  const { project } = useProject();
  const [target, setTarget] = useState("");
  const complete = useMutation({
    mutationFn: () => apiPost(`/projects/${project.key}/sprints/${sprint.id}/complete`, { carry_to: target || null }),
    onSuccess: () => {
      onDone();
      onClose();
      notify.success("Sprint completed.");
    },
  });
  const unfinished = sprint.issue_count - sprint.done_count;
  return (
    <Modal open onClose={onClose} title={`Complete ${sprint.name}?`} description={`${unfinished} unfinished item${unfinished === 1 ? "" : "s"} will move on. Finished items stay with this sprint.`}>
      <Field label="Move unfinished items to" hint="A planned sprint, or the backlog to decide later.">
        {(p) => (
          <NativeSelect {...p} value={target} onChange={(e) => setTarget(e.target.value)}>
            <option value="">The backlog (no sprint)</option>
            {planned.map((s) => <option key={s.id} value={s.id}>{s.name}</option>)}
          </NativeSelect>
        )}
      </Field>
      {complete.error ? <Alert variant="destructive">{errorText(complete.error)}</Alert> : null}
      <FormActions>
        <Button variant="ghost" onClick={onClose}>Cancel</Button>
        <Button disabled={complete.isPending} onClick={() => complete.mutate()}>{complete.isPending ? "Completing…" : "Complete sprint"}</Button>
      </FormActions>
    </Modal>
  );
}
