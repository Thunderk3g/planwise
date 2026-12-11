"use client";

import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import Link from "next/link";
import { useState } from "react";

import { EmptyState, ErrorState, Loading } from "@/components/page";
import { useProject } from "@/components/project/context";
import { Alert } from "@/components/ui/alert";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Card, CardContent } from "@/components/ui/card";
import { Modal } from "@/components/modal";
import { Field } from "@/components/form";
import { Input } from "@/components/ui/input";
import { NativeSelect } from "@/components/ui/native-select";
import { Textarea } from "@/components/ui/textarea";
import { apiDelete, apiGet, apiPost, errorText, fieldErrors } from "@/lib/api";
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
  const start = useMutation({ mutationFn: (id: string) => apiPost(`/projects/${project.key}/sprints/${id}/start`), onSuccess: refresh });
  const remove = useMutation({ mutationFn: (id: string) => apiDelete(`/projects/${project.key}/sprints/${id}`), onSuccess: refresh });
  const canManage = isAdmin && !project.is_archived;

  if (!project.sprints_enabled) {
    return <Alert variant="info">Sprints are turned off for this project.{isAdmin ? " Turn them on in Settings." : ""}</Alert>;
  }
  if (sprints.isPending) return <Loading />;
  if (sprints.error) return <ErrorState error={sprints.error} />;
  const planned = sprints.data.filter((s) => s.state === "planned");
  const error = start.error ?? remove.error;

  return (
    <div className="flex flex-col gap-4">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <p className="text-sm text-muted-foreground">Add items to a sprint from the item&apos;s Sprint field. The board shows the active sprint.</p>
        {canManage ? <Button onClick={() => setCreating(true)}>New sprint</Button> : null}
      </div>
      {error ? <Alert variant="destructive">{errorText(error)}</Alert> : null}
      {sprints.data.length === 0 ? (
        <EmptyState title="No sprints yet">A sprint is a time-box, usually one or two weeks, for a set of items.</EmptyState>
      ) : (
        sprints.data.map((sprint) => (
          <Card key={sprint.id}>
            <CardContent className="flex flex-col gap-2">
              <div className="flex flex-wrap items-center gap-2">
                <h2 className="text-lg font-semibold">{sprint.name}</h2>
                <Badge variant={STATE[sprint.state].tone}>{STATE[sprint.state].label}</Badge>
                <span className="text-sm text-muted-foreground">
                  {sprint.start_date ? formatDueDate(sprint.start_date) : "No start date"} – {sprint.end_date ? formatDueDate(sprint.end_date) : "no end date"}
                </span>
              </div>
              {sprint.goal ? <p className="text-sm">{sprint.goal}</p> : null}
              <div className="flex items-center gap-3 text-sm">
                <progress value={sprint.done_count} max={Math.max(sprint.issue_count, 1)} className="h-2 w-40" aria-label="Done" />
                <span>
                  {sprint.done_count} of {sprint.issue_count} done{project.story_points_enabled ? ` · ${sprint.points} points` : ""}
                </span>
                <Link className="underline" href={`/p/${project.key}/list?sprint=${sprint.id}`}>
                  See items
                </Link>
              </div>
              {canManage ? (
                <div className="flex flex-wrap gap-2">
                  {sprint.state === "planned" ? (
                    <>
                      <Button size="sm" onClick={() => start.mutate(sprint.id)}>Start sprint</Button>
                      <Button size="sm" variant="ghost" onClick={() => remove.mutate(sprint.id)}>Delete</Button>
                    </>
                  ) : null}
                  {sprint.state === "active" ? <Button size="sm" onClick={() => setCompleting(sprint)}>Complete sprint…</Button> : null}
                </div>
              ) : null}
            </CardContent>
          </Card>
        ))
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
    },
  });
  const errors = fieldErrors(create.error);
  return (
    <Modal open onClose={onClose} title="New sprint">
      <form className="flex flex-col gap-3" onSubmit={(e) => { e.preventDefault(); create.mutate(); }}>
        <Field label="Name" error={errors.name}>{(p) => <Input {...p} value={form.name} onChange={(e) => setForm({ ...form, name: e.target.value })} required autoFocus />}</Field>
        <Field label="Goal (optional)">{(p) => <Textarea {...p} value={form.goal} onChange={(e) => setForm({ ...form, goal: e.target.value })} />}</Field>
        <div className="grid grid-cols-2 gap-3">
          <Field label="Start">{(p) => <Input {...p} type="date" value={form.start_date} onChange={(e) => setForm({ ...form, start_date: e.target.value })} />}</Field>
          <Field label="End" error={errors.end_date}>{(p) => <Input {...p} type="date" value={form.end_date} onChange={(e) => setForm({ ...form, end_date: e.target.value })} />}</Field>
        </div>
        {create.error && !Object.keys(errors).length ? <Alert variant="destructive">{errorText(create.error)}</Alert> : null}
        <div className="flex justify-end gap-2">
          <Button variant="ghost" onClick={onClose}>Cancel</Button>
          <Button type="submit" disabled={create.isPending}>Create sprint</Button>
        </div>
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
    },
  });
  const unfinished = sprint.issue_count - sprint.done_count;
  return (
    <Modal open onClose={onClose} title={`Complete ${sprint.name}?`} description={`${unfinished} unfinished item${unfinished === 1 ? "" : "s"} will move on. Finished items stay with this sprint.`}>
      <Field label="Move unfinished items to">
        {(p) => (
          <NativeSelect {...p} value={target} onChange={(e) => setTarget(e.target.value)}>
            <option value="">The backlog (no sprint)</option>
            {planned.map((s) => <option key={s.id} value={s.id}>{s.name}</option>)}
          </NativeSelect>
        )}
      </Field>
      {complete.error ? <Alert variant="destructive">{errorText(complete.error)}</Alert> : null}
      <div className="flex justify-end gap-2">
        <Button variant="ghost" onClick={onClose}>Cancel</Button>
        <Button disabled={complete.isPending} onClick={() => complete.mutate()}>Complete sprint</Button>
      </div>
    </Modal>
  );
}
