"use client";

/**
 * "Create": pick a template, give it a title, optionally fill in more details (M21).
 * Everything typed is kept as a draft in the browser until it is saved.
 */
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { usePathname, useRouter } from "next/navigation";
import { useEffect, useState } from "react";

import { DueDateInput, EpicSelect, LabelPicker, PersonSelect, PrioritySelect, TaskListSelect, TypeSelect } from "@/components/issue/fields";
import { MarkdownEditor } from "@/components/markdown-editor";
import { activePeople, useLabels, useMembers, useTemplates } from "@/components/project/data";
import { useOutline } from "@/components/project/planning";
import { useMe } from "@/components/session";
import { Alert } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { Dialog } from "@/components/ui/dialog";
import { Field, Input, Select } from "@/components/ui/input";
import { apiGet, apiPost, errorText, fieldErrors } from "@/lib/api";
import { refreshProgress } from "@/lib/progress";
import { useDraft } from "@/lib/drafts";
import { projectKeyOf } from "@/lib/issues";
import type { IssueDetail, IssueType, Project, Template } from "@/lib/types";
import { cn } from "@/lib/utils";
import { useUploader } from "@/components/issue/uploads";

type Draft = {
  template: string | null;
  title: string;
  description: string;
  type: IssueType;
  priority: number;
  assignee: string | null;
  due: string | null;
  parent: string | null;
  labels: string[];
  points: string;
  // Added later: a draft saved before these existed has none of them.
  start?: string | null;
  estimate?: string;
  list?: string | null;
};

const EMPTY: Draft = {
  template: null,
  title: "",
  description: "",
  type: "task",
  priority: 3,
  assignee: null,
  due: null,
  parent: null,
  labels: [],
  points: "",
};

/** The project in the current URL, if any (/p/MKT/..., /i/MKT-42). */
export function useRouteProjectKey(): string | null {
  const pathname = usePathname();
  const project = /^\/p\/([^/]+)/.exec(pathname);
  if (project) return decodeURIComponent(project[1]).toUpperCase();
  const issue = /^\/i\/([^/]+)/.exec(pathname);
  if (issue) return projectKeyOf(decodeURIComponent(issue[1]));
  return null;
}

export function CreateButton() {
  const readOnly = useMe().licence.expired;
  const [open, setOpen] = useState(false);
  useEffect(() => {
    const onKey = (event: KeyboardEvent) => {
      const target = event.target as HTMLElement;
      // Not while another dialog is open, and not when something else already used the key.
      if (event.defaultPrevented || document.querySelector("dialog[open], [aria-modal='true']")) return;
      if (event.key === "c" && !event.metaKey && !event.ctrlKey && !event.altKey && !/input|textarea|select/i.test(target.tagName) && !target.isContentEditable) {
        event.preventDefault();
        if (!readOnly) setOpen(true);
      }
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [readOnly]);
  return (
    <>
      <Button
        onClick={() => setOpen(true)}
        className="font-semibold"
        aria-keyshortcuts="c"
        disabled={readOnly}
        title={readOnly ? "The licence has ended, so Planwise is read-only." : undefined}
      >
        + Create
      </Button>
      {open ? <CreateDialog onClose={() => setOpen(false)} /> : null}
    </>
  );
}

function CreateDialog({ onClose }: { onClose: () => void }) {
  const routeKey = useRouteProjectKey();
  const projects = useQuery({ queryKey: ["projects", { archived: false }], queryFn: () => apiGet<Project[]>("/projects") });
  const writable = (projects.data ?? []).filter((p) => !p.is_archived && (p.role === "member" || p.role === "admin"));
  const [chosen, setChosen] = useState<string | null>(null);
  const projectKey = chosen ?? (routeKey && writable.some((p) => p.key === routeKey) ? routeKey : writable[0]?.key ?? null);
  const project = writable.find((p) => p.key === projectKey) ?? null;

  return (
    <Dialog open onClose={onClose} title="Create" className="w-[min(44rem,calc(100vw-2rem))]">
      {projects.isPending ? (
        <p role="status">Loading…</p>
      ) : !project ? (
        <Alert tone="info">
          You can&apos;t create items yet: you need to be a member of a project. Ask your team lead or a Planwise admin.
        </Alert>
      ) : (
        <>
          {writable.length > 1 ? (
            <Field label="Project">
              {(props) => (
                <Select {...props} value={project.key} onChange={(e) => setChosen(e.target.value)}>
                  {writable.map((p) => (
                    <option key={p.id} value={p.key}>
                      {p.name} ({p.key})
                    </option>
                  ))}
                </Select>
              )}
            </Field>
          ) : null}
          <CreateForm key={project.key} project={project} onClose={onClose} />
        </>
      )}
    </Dialog>
  );
}

function CreateForm({ project, onClose }: { project: Project; onClose: () => void }) {
  const me = useMe();
  const router = useRouter();
  const queryClient = useQueryClient();
  const templates = useTemplates(project.key);
  const members = useMembers(project.key);
  const labels = useLabels(project.key);
  const draft = useDraft<Draft>(me.user.id, `new:${project.key}`, EMPTY);
  const value = draft.value;
  const set = (patch: Partial<Draft>) => draft.setValue({ ...value, ...patch });
  const [moreOpen, setMoreOpen] = useState(false);
  const people = activePeople(members.data);
  const uploader = useUploader(project.key);
  const outline = useOutline(project.key, moreOpen);

  const create = useMutation({
    mutationFn: () =>
      apiPost<IssueDetail>(`/projects/${project.key}/issues`, {
        title: value.title,
        description_md: value.description,
        template_key: value.template && value.template !== "blank" ? value.template : null,
        type: value.type,
        priority: value.priority,
        assignee_id: value.assignee,
        due_date: value.due,
        parent_id: value.parent,
        label_ids: value.labels,
        story_points: value.points === "" ? null : Number(value.points),
        start_date: value.start || null,
        estimate_hours: value.estimate ? Number(value.estimate) : null,
        task_list_id: value.type === "epic" ? null : value.list || null,
      }),
    onSuccess: (issue) => {
      draft.clear();
      void queryClient.invalidateQueries({ queryKey: ["issues"] });
      refreshProgress(queryClient, project.key);
      void queryClient.invalidateQueries({ queryKey: ["board", project.key] });
      onClose();
      router.push(`/i/${issue.key}`);
    },
  });
  const errors = fieldErrors(create.error);

  function chooseTemplate(template: Template) {
    set({
      template: template.key,
      type: template.type,
      description: value.description.trim() ? value.description : template.body,
    });
  }

  if (!value.template) {
    return (
      <div className="flex flex-col gap-3">
        {draft.restored ? <Alert tone="info">We kept what you started earlier.</Alert> : null}
        <p className="text-sm text-muted-foreground">What would you like to create in {project.name}?</p>
        <div className="grid gap-2 sm:grid-cols-2">
          {(templates.data ?? []).map((template) => (
            <button
              key={template.key}
              type="button"
              onClick={() => chooseTemplate(template)}
              className="flex flex-col items-start gap-1 rounded-lg border p-4 text-left hover:border-ring hover:bg-accent focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring"
            >
              <span className="font-semibold">{template.name}</span>
              <span className="text-sm text-muted-foreground">{template.summary}</span>
            </button>
          ))}
        </div>
        <div className="flex justify-end">
          <Button variant="ghost" onClick={onClose}>
            Cancel
          </Button>
        </div>
      </div>
    );
  }

  const templateName = templates.data?.find((t) => t.key === value.template)?.name ?? "Blank";
  return (
    <form
      className="flex flex-col gap-4"
      onSubmit={(e) => {
        e.preventDefault();
        create.mutate();
      }}
    >
      {draft.restored ? <Alert tone="info">We kept what you started earlier.</Alert> : null}
      <div className="flex items-center justify-between gap-2 text-sm">
        <span>
          Template: <strong>{templateName}</strong>
        </span>
        <Button variant="link" onClick={() => set({ template: null })}>
          Change
        </Button>
      </div>
      {create.error && !Object.keys(errors).length ? <Alert tone="danger">{errorText(create.error)}</Alert> : null}
      <Field label="Title" hint="A short summary people will recognise." error={errors.title}>
        {(props) => <Input {...props} value={value.title} onChange={(e) => set({ title: e.target.value })} autoFocus required maxLength={255} />}
      </Field>
      <div className="flex flex-col gap-1.5">
        <span className="text-sm font-medium">Description</span>
        <MarkdownEditor
          label="Description"
          value={value.description}
          onChange={(description) => set({ description })}
          people={people}
          onUpload={uploader}
          rows={9}
        />
        {errors.description_md ? <p className="text-sm text-danger">{errors.description_md}</p> : null}
      </div>
      <div className="rounded-md border">
        <button
          type="button"
          className="flex w-full items-center justify-between px-3 py-2 text-sm font-medium"
          aria-expanded={moreOpen}
          onClick={() => setMoreOpen((o) => !o)}
        >
          More details (optional)
          <span aria-hidden>{moreOpen ? "▴" : "▾"}</span>
        </button>
        <div className={cn("grid gap-3 border-t p-3 sm:grid-cols-2", !moreOpen && "hidden")}>
          <Field
            label="Type"
            hint="Task: a piece of work. Bug: something broken. Story: a feature from the user's side. Epic: a big goal that groups other items."
            error={errors.type}
          >
            {(props) => <TypeSelect {...props} value={value.type} onChange={(type) => set({ type, parent: type === "epic" ? null : value.parent })} />}
          </Field>
          <Field label="Priority">{(props) => <PrioritySelect {...props} value={value.priority} onChange={(priority) => set({ priority })} />}</Field>
          <Field label="Assignee" error={errors.assignee_id}>
            {(props) => <PersonSelect {...props} people={people} value={value.assignee} onChange={(assignee) => set({ assignee })} />}
          </Field>
          <Field label="Start date" error={errors.start_date}>
            {(props) => <Input {...props} type="date" value={value.start ?? ""} onChange={(e) => set({ start: e.target.value || null })} />}
          </Field>
          <Field label="Due date" error={errors.due_date}>
            {(props) => <DueDateInput {...props} value={value.due} onChange={(due) => set({ due })} />}
          </Field>
          {value.type !== "epic" ? (
            <Field label="Task list" hint="Groups related tasks, for example Design or Testing. Choose + New task list to add one." error={errors.task_list_id}>
              {(props) => (
                <TaskListSelect
                  {...props}
                  projectKey={project.key}
                  lists={outline.data?.task_lists ?? []}
                  phases={outline.data?.phases ?? []}
                  value={value.list ?? null}
                  onChange={(list) => set({ list })}
                />
              )}
            </Field>
          ) : null}
          <Field label="Estimate (hours)" error={errors.estimate_hours}>
            {(props) => <Input {...props} type="number" min={0} max={9999} step={0.5} value={value.estimate ?? ""} onChange={(e) => set({ estimate: e.target.value })} />}
          </Field>
          {value.type !== "epic" ? (
            <Field label="Epic" hint="Optional: the bigger goal this item belongs to. Choose + Create epic to add one." error={errors.parent_id}>
              {(props) => <EpicSelect {...props} projectKey={project.key} value={value.parent} onChange={(parent) => set({ parent })} />}
            </Field>
          ) : null}
          {project.story_points_enabled ? (
            <Field label="Story points" error={errors.story_points}>
              {(props) => (
                <Input {...props} type="number" min={0} max={999} value={value.points} onChange={(e) => set({ points: e.target.value })} />
              )}
            </Field>
          ) : null}
          <div className="flex flex-col gap-1.5 sm:col-span-2">
            <span className="text-sm font-medium">Labels</span>
            <LabelPicker labels={labels.data ?? []} value={value.labels} onChange={(ids) => set({ labels: ids })} />
          </div>
        </div>
      </div>
      <div className="flex flex-wrap justify-between gap-2">
        <Button
          variant="ghost"
          onClick={() => {
            draft.clear();
            draft.reset(EMPTY);
            onClose();
          }}
        >
          Discard
        </Button>
        <div className="flex gap-2">
          <Button variant="outline" onClick={onClose}>
            Close (keep draft)
          </Button>
          <Button type="submit" disabled={create.isPending || !value.title.trim()}>
            {create.isPending ? "Creating…" : "Create"}
          </Button>
        </div>
      </div>
    </form>
  );
}
