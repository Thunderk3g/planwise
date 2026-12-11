"use client";

import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { FolderKanbanIcon, PlusIcon, XIcon } from "lucide-react";
import Link from "next/link";
import { useRouter } from "next/navigation";
import { useState } from "react";

import { FilterBar, FilterSelect } from "@/components/filter-bar";
import { CheckboxField, ChoiceCards, Field, FormActions, SwitchField } from "@/components/form";
import { Modal } from "@/components/modal";
import { CardGridSkeleton, EmptyState, ErrorState, PageHeader } from "@/components/page";
import { ProjectAvatar } from "@/components/project/avatar";
import { Progress, dateRange } from "@/components/project/planning";
import { useMe } from "@/components/session";
import { Alert } from "@/components/ui/alert";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { NativeSelect } from "@/components/ui/native-select";
import { Textarea } from "@/components/ui/textarea";
import { apiGet, apiPost, errorText, fieldErrors } from "@/lib/api";
import { directoryCut, useDirectory } from "@/lib/directory";
import { notify } from "@/lib/notify";
import type { Project, ProjectGroup, ProjectTemplate } from "@/lib/types";

const ROLE_LABEL = { admin: "Project admin", member: "Member", viewer: "View only" } as const;

export default function ProjectsPage() {
  const me = useMe();
  const [showArchived, setShowArchived] = useState(false);
  const [creating, setCreating] = useState(false);
  const [group, setGroup] = useState<string | null>(null);
  const projects = useQuery({
    queryKey: ["projects", { archived: showArchived }],
    queryFn: () => apiGet<Project[]>(`/projects?include_archived=${showArchived}`),
  });
  const groups = useQuery({ queryKey: ["project-groups"], queryFn: () => apiGet<ProjectGroup[]>("/project-groups") });
  const used = (groups.data ?? []).filter((g) => g.project_count > 0);
  const shown = (projects.data ?? []).filter((p) => !group || (group === "none" ? !p.group : p.group?.id === group));
  const clear = () => {
    setGroup(null);
    setShowArchived(false);
  };

  return (
    <>
      <PageHeader
        title="Projects"
        description="Each team works in its own project. Open one to see its tasks, board and people."
        actions={
          me.user.is_admin ? (
            <Button onClick={() => setCreating(true)}>
              <PlusIcon aria-hidden />
              New project
            </Button>
          ) : null
        }
      />
      <FilterBar label="Filter projects" active={group !== null || showArchived} onClear={clear}>
        {used.length ? (
          <FilterSelect
            label="Group"
            allLabel="All groups"
            value={group}
            onValueChange={setGroup}
            options={[...used.map((g) => ({ value: g.id, label: `${g.name} (${g.project_count})` })), { value: "none", label: "No group" }]}
          />
        ) : null}
        <SwitchField label="Show archived" checked={showArchived} onCheckedChange={setShowArchived} className="items-center" />
      </FilterBar>
      {projects.isPending ? (
        <CardGridSkeleton />
      ) : projects.error ? (
        <ErrorState error={projects.error} onRetry={() => void projects.refetch()} />
      ) : projects.data.length === 0 ? (
        <EmptyState
          icon={<FolderKanbanIcon />}
          title="No projects yet"
          action={
            me.user.is_admin ? (
              <Button onClick={() => setCreating(true)}>
                <PlusIcon aria-hidden />
                Create the first project
              </Button>
            ) : null
          }
        >
          {me.user.is_admin
            ? "Create a project for each team. You can then invite people and add them as members."
            : "You're not a member of any project yet. Ask your team lead or a Planwise admin to add you."}
        </EmptyState>
      ) : shown.length === 0 ? (
        <EmptyState
          compact
          title="No project in this group"
          action={
            <Button variant="outline" size="sm" onClick={clear}>
              <XIcon aria-hidden />
              Clear filters
            </Button>
          }
        >
          Choose another group, or clear the filters to see every project.
        </EmptyState>
      ) : (
        <ul className="grid gap-3 sm:grid-cols-2 sm:gap-4 xl:grid-cols-3 min-[1800px]:grid-cols-4">
          {shown.map((project) => (
            <li key={project.id}>
              <Link
                href={`/p/${project.key}`}
                className="flex h-full flex-col gap-2 rounded-lg border bg-card p-4 shadow-xs outline-none transition-colors hover:border-ring focus-visible:border-ring focus-visible:ring-[3px] focus-visible:ring-ring/50"
              >
                <div className="flex items-start justify-between gap-2">
                  <span className="flex items-center gap-2">
                    <ProjectAvatar projectKey={project.key} />
                    <span className="font-mono text-sm text-muted-foreground">{project.key}</span>
                  </span>
                  <div className="flex flex-wrap justify-end gap-1">
                    {project.group ? <Badge variant="outline">{project.group.name}</Badge> : null}
                    {project.is_archived ? <Badge variant="warning">Archived</Badge> : null}
                    {project.role ? <Badge>{ROLE_LABEL[project.role]}</Badge> : null}
                  </div>
                </div>
                <div className="flex flex-col gap-1">
                  <h2 className="text-lg leading-snug font-semibold">{project.name}</h2>
                  {project.description ? <p className="line-clamp-2 text-sm text-muted-foreground">{project.description}</p> : null}
                </div>
                <div className="mt-auto flex flex-col gap-1 pt-1 text-sm text-muted-foreground">
                  <span className="flex items-center justify-between gap-2">
                    <Progress percent={project.percent_complete ?? 0} />
                    <span>
                      {project.done_count ?? 0}/{project.task_count ?? 0} tasks
                    </span>
                  </span>
                  <span className="flex items-center justify-between gap-2">
                    <span className="truncate">{project.owner ? `Owner: ${project.owner.display_name}` : "No owner"}</span>
                    <span className="whitespace-nowrap">{dateRange(project.start_date, project.end_date)}</span>
                  </span>
                  <span>
                    {project.open_issues ?? 0} open {project.open_issues === 1 ? "item" : "items"}
                    {project.phase_count ? ` · ${project.phase_count} phase${project.phase_count === 1 ? "" : "s"}` : ""}
                  </span>
                </div>
              </Link>
            </li>
          ))}
        </ul>
      )}
      {creating ? <CreateProjectDialog onClose={() => setCreating(false)} groups={groups.data ?? []} /> : null}
    </>
  );
}

// Radix radio items cannot have an empty value; this stands for "no template".
const BLANK = "blank";

function CreateProjectDialog({ onClose, groups }: { onClose: () => void; groups: ProjectGroup[] }) {
  const me = useMe();
  const router = useRouter();
  const queryClient = useQueryClient();
  const templates = useQuery({ queryKey: ["project-templates"], queryFn: () => apiGet<ProjectTemplate[]>("/project-templates"), staleTime: 600_000 });
  const people = useDirectory();
  const ownerCut = directoryCut(people.data);
  const [form, setForm] = useState({
    key: "",
    name: "",
    description: "",
    owner_id: me.user.id,
    group_id: "",
    new_group: "",
    start_date: "",
    end_date: "",
    is_strict: false,
    template_key: "",
  });
  const set = (patch: Partial<typeof form>) => setForm((prev) => ({ ...prev, ...patch }));
  const create = useMutation({
    mutationFn: async () => {
      let groupId = form.group_id || null;
      if (form.group_id === "new" && form.new_group.trim()) {
        groupId = (await apiPost<ProjectGroup>("/project-groups", { name: form.new_group })).id;
      } else if (form.group_id === "new") {
        groupId = null;
      }
      return apiPost<Project>("/projects", {
        key: form.key,
        name: form.name,
        description: form.description,
        owner_id: form.owner_id || null,
        group_id: groupId,
        start_date: form.start_date || null,
        end_date: form.end_date || null,
        is_strict: form.is_strict,
        template_key: form.template_key || null,
      });
    },
    onSuccess: (project) => {
      void queryClient.invalidateQueries({ queryKey: ["projects"] });
      void queryClient.invalidateQueries({ queryKey: ["project-groups"] });
      void queryClient.invalidateQueries({ queryKey: ["home"] });
      onClose();
      notify.success(`Project ${project.name} created.`);
      router.push(form.template_key ? `/p/${project.key}/tasks` : `/p/${project.key}/settings?tab=members`);
    },
  });
  const errors = fieldErrors(create.error);
  const chosen = templates.data?.find((t) => t.key === form.template_key);

  return (
    <Modal open onClose={onClose} title="New project" description="A project holds one team's tasks, board, documents and people." size="xl">
      <form
        className="flex flex-col gap-4"
        onSubmit={(e) => {
          e.preventDefault();
          create.mutate();
        }}
      >
        {create.error && !Object.keys(errors).length ? <Alert variant="destructive">{errorText(create.error)}</Alert> : null}
        <ChoiceCards
          label="Start from"
          value={form.template_key || BLANK}
          onValueChange={(value) => set({ template_key: value === BLANK ? "" : value })}
          error={errors.template_key}
          hint={chosen ? `Phases: ${chosen.phases.map((p) => `${p.name} (${p.days} days)`).join(" → ")}. Dates are worked out from the start date.` : undefined}
          options={[
            { value: BLANK, label: "Blank project", description: "No phases or tasks. Add your own." },
            ...(templates.data ?? []).map((template) => ({
              value: template.key,
              label: template.name,
              description: `${template.summary} ${template.phases.length} phases, ${template.phases.reduce((n, p) => n + p.task_count, 0)} tasks, ${template.days} days.`,
            })),
          ]}
        />
        <div className="grid gap-4 sm:grid-cols-[minmax(0,1fr)_10rem]">
          <Field label="Name" hint="For example: Marketing" error={errors.name}>
            {(props) => <Input {...props} value={form.name} onChange={(e) => set({ name: e.target.value })} required autoFocus />}
          </Field>
          <Field label="Key" hint="2 to 10 letters or digits, like MKT." error={errors.key}>
            {(props) => (
              <Input
                {...props}
                value={form.key}
                maxLength={10}
                onChange={(e) => set({ key: e.target.value.toUpperCase().replace(/[^A-Z0-9]/g, "") })}
                required
                className="font-mono"
              />
            )}
          </Field>
        </div>
        <Field label="Description" optional error={errors.description}>
          {(props) => <Textarea {...props} value={form.description} onChange={(e) => set({ description: e.target.value })} className="min-h-16" />}
        </Field>
        <div className="grid gap-4 sm:grid-cols-2">
          <Field label="Owner" hint={`The owner becomes a project admin.${ownerCut ? ` ${ownerCut}` : ""}`} error={errors.owner_id}>
            {(props) => (
              <NativeSelect {...props} value={form.owner_id} onChange={(e) => set({ owner_id: e.target.value })}>
                {(people.data?.people ?? [{ id: me.user.id, display_name: me.user.display_name, email: me.user.email }]).map((person) => (
                  <option key={person.id} value={person.id}>
                    {person.display_name}
                  </option>
                ))}
              </NativeSelect>
            )}
          </Field>
          <Field label="Group" error={errors.group_id}>
            {(props) => (
              <NativeSelect {...props} value={form.group_id} onChange={(e) => set({ group_id: e.target.value })}>
                <option value="">No group</option>
                {groups.map((g) => (
                  <option key={g.id} value={g.id}>
                    {g.name}
                  </option>
                ))}
                <option value="new">New group…</option>
              </NativeSelect>
            )}
          </Field>
          {form.group_id === "new" ? (
            <Field label="New group name" className="sm:col-span-2" error={errors.name && form.new_group ? errors.name : undefined}>
              {(props) => <Input {...props} value={form.new_group} maxLength={80} onChange={(e) => set({ new_group: e.target.value })} />}
            </Field>
          ) : null}
          <Field label="Start date" error={errors.start_date}>
            {(props) => <Input {...props} type="date" value={form.start_date} onChange={(e) => set({ start_date: e.target.value })} />}
          </Field>
          <Field label="End date" error={errors.end_date}>
            {(props) => <Input {...props} type="date" value={form.end_date} onChange={(e) => set({ end_date: e.target.value })} />}
          </Field>
        </div>
        <CheckboxField
          label={<span className="font-medium">Strict project</span>}
          hint="Task dates must fall between the project's start and end dates."
          checked={form.is_strict}
          onCheckedChange={(is_strict) => set({ is_strict })}
        />
        <FormActions>
          <Button variant="ghost" onClick={onClose}>
            Cancel
          </Button>
          <Button type="submit" disabled={create.isPending}>
            {create.isPending ? "Creating…" : "Create project"}
          </Button>
        </FormActions>
      </form>
    </Modal>
  );
}
