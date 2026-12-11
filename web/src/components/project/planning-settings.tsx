"use client";

/** Project settings for planning: owner, group and dates; which tabs show; custom fields; rules; teams. */
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";

import { ErrorState, Loading } from "@/components/page";
import { MODULE_LABEL, projectQueryKey, useProject } from "@/components/project/context";
import { activePeople, useMembers, useStatuses } from "@/components/project/data";
import { Alert } from "@/components/ui/alert";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import { Field } from "@/components/form";
import { Input } from "@/components/ui/input";
import { NativeSelect } from "@/components/ui/native-select";
import { apiDelete, apiGet, apiPatch, apiPost, errorText, fieldErrors } from "@/lib/api";
import { PRIORITY_LABEL } from "@/lib/issues";
import type { CustomField, ModuleKey, Project, ProjectGroup, Role, Team, WorkflowRule } from "@/lib/types";

function useSaveProject() {
  const { project } = useProject();
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (changes: Record<string, unknown>) => apiPatch<Project>(`/projects/${project.key}`, changes),
    onSuccess: (updated) => {
      queryClient.setQueryData(projectQueryKey(project.key), updated);
      void queryClient.invalidateQueries({ queryKey: ["projects"] });
      void queryClient.invalidateQueries({ queryKey: ["project-groups"] });
    },
  });
}

/** Owner, group, start and end dates, and the strict-dates switch. */
export function PlanSettings() {
  const { project } = useProject();
  const members = useMembers(project.key);
  const groups = useQuery({ queryKey: ["project-groups"], queryFn: () => apiGet<ProjectGroup[]>("/project-groups") });
  const [form, setForm] = useState({
    owner_id: project.owner_id ?? "",
    group_id: project.group_id ?? "",
    start_date: project.start_date ?? "",
    end_date: project.end_date ?? "",
    is_strict: project.is_strict,
  });
  const [saved, setSaved] = useState(false);
  const save = useSaveProject();
  const errors = fieldErrors(save.error);
  const set = (patch: Partial<typeof form>) => {
    setSaved(false);
    setForm((prev) => ({ ...prev, ...patch }));
  };
  return (
    <Card>
      <CardHeader>
        <CardTitle>Plan</CardTitle>
        <p className="text-sm text-muted-foreground">Who owns the project, which group it belongs to and when it runs.</p>
      </CardHeader>
      <CardContent>
        <form
          className="flex max-w-xl flex-col gap-4"
          onSubmit={(e) => {
            e.preventDefault();
            save.mutate(
              {
                owner_id: form.owner_id || null,
                group_id: form.group_id || null,
                start_date: form.start_date || null,
                end_date: form.end_date || null,
                is_strict: form.is_strict,
              },
              { onSuccess: () => setSaved(true) },
            );
          }}
        >
          {save.error && !Object.keys(errors).length ? <Alert variant="destructive">{errorText(save.error)}</Alert> : null}
          {saved ? <Alert variant="success">Saved.</Alert> : null}
          <div className="grid gap-4 sm:grid-cols-2">
            <Field label="Owner" error={errors.owner_id}>
              {(props) => (
                <NativeSelect {...props} value={form.owner_id} disabled={project.is_archived} onChange={(e) => set({ owner_id: e.target.value })}>
                  <option value="">No owner</option>
                  {activePeople(members.data).map((person) => (
                    <option key={person.id} value={person.id}>
                      {person.display_name}
                    </option>
                  ))}
                </NativeSelect>
              )}
            </Field>
            <Field label="Group" hint="A Planwise admin creates groups." error={errors.group_id}>
              {(props) => (
                <NativeSelect {...props} value={form.group_id} disabled={project.is_archived} onChange={(e) => set({ group_id: e.target.value })}>
                  <option value="">No group</option>
                  {(groups.data ?? []).map((group) => (
                    <option key={group.id} value={group.id}>
                      {group.name}
                    </option>
                  ))}
                </NativeSelect>
              )}
            </Field>
            <Field label="Start date" error={errors.start_date}>
              {(props) => <Input {...props} type="date" value={form.start_date} disabled={project.is_archived} onChange={(e) => set({ start_date: e.target.value })} />}
            </Field>
            <Field label="End date" error={errors.end_date}>
              {(props) => <Input {...props} type="date" value={form.end_date} disabled={project.is_archived} onChange={(e) => set({ end_date: e.target.value })} />}
            </Field>
          </div>
          <label className="flex items-start gap-3 text-sm">
            <input type="checkbox" className="mt-1 h-4 w-4" checked={form.is_strict} disabled={project.is_archived} onChange={(e) => set({ is_strict: e.target.checked })} />
            <span>
              <span className="font-medium">Strict project</span>
              <span className="block text-muted-foreground">Task dates must fall between the project&apos;s start and end dates.</span>
            </span>
          </label>
          {errors.is_strict ? <p className="text-sm text-danger">{errors.is_strict}</p> : null}
          <div>
            <Button type="submit" disabled={save.isPending || project.is_archived}>
              Save
            </Button>
          </div>
        </form>
      </CardContent>
    </Card>
  );
}

const MODULE_HINT: Record<ModuleKey, string> = {
  dashboard: "Progress, phases, hours and overdue work.",
  tasks: "The tree of phases, task lists, tasks and sub-tasks.",
  list: "A sortable table of every item.",
  gantt: "Tasks drawn on a timeline with their links.",
  calendar: "Items by due date.",
  bugs: "Every item of the Bug type.",
  timesheet: "Hours planned and logged in this project.",
  documents: "Every file attached to a task.",
  pages: "Written pages such as the plan or meeting notes.",
  meetings: "Recorded meetings turned into minutes and proposed tasks. Shown only to people allowed to use Meetings and AI.",
};

/** Switch project tabs on and off. The board and settings always stay. */
export function ModulesSettings() {
  const { project } = useProject();
  const save = useSaveProject();
  const keys = Object.keys(MODULE_LABEL) as ModuleKey[];
  return (
    <Card>
      <CardHeader>
        <CardTitle>Tabs</CardTitle>
        <p className="text-sm text-muted-foreground">Choose which tabs this project shows. Turning a tab off hides it for everyone; nothing is deleted.</p>
      </CardHeader>
      <CardContent className="flex flex-col gap-3">
        {save.error ? <Alert variant="destructive">{errorText(save.error)}</Alert> : null}
        {keys.map((key) => (
          <label key={key} className="flex items-start gap-3">
            <input
              type="checkbox"
              className="mt-1 h-4 w-4"
              checked={project.modules?.[key] !== false}
              disabled={project.is_archived || save.isPending}
              onChange={(e) => save.mutate({ modules: { [key]: e.target.checked } })}
            />
            <span className="flex flex-col">
              <span className="font-medium">{MODULE_LABEL[key]}</span>
              <span className="text-sm text-muted-foreground">{MODULE_HINT[key]}</span>
            </span>
          </label>
        ))}
      </CardContent>
    </Card>
  );
}

const KIND_LABEL: Record<CustomField["kind"], string> = { text: "Text", number: "Number", date: "Date", select: "Pick list" };

export function FieldsSettings() {
  const { project } = useProject();
  const queryClient = useQueryClient();
  const key = ["project", project.key, "fields"];
  const fields = useQuery({ queryKey: key, queryFn: () => apiGet<CustomField[]>(`/projects/${project.key}/fields`) });
  const [form, setForm] = useState({ name: "", kind: "text" as CustomField["kind"], options: "" });
  const refresh = () => void queryClient.invalidateQueries({ queryKey: key });
  const add = useMutation({
    mutationFn: () =>
      apiPost(`/projects/${project.key}/fields`, {
        name: form.name,
        kind: form.kind,
        options: form.kind === "select" ? form.options.split(",").map((o) => o.trim()).filter(Boolean) : [],
      }),
    onSuccess: () => {
      setForm({ name: "", kind: "text", options: "" });
      refresh();
    },
  });
  const remove = useMutation({ mutationFn: (id: string) => apiDelete(`/projects/${project.key}/fields/${id}`), onSuccess: refresh });
  const errors = fieldErrors(add.error);
  return (
    <Card>
      <CardHeader>
        <CardTitle>Custom fields</CardTitle>
        <p className="text-sm text-muted-foreground">Extra details shown on every task in this project, such as a cost or a platform.</p>
      </CardHeader>
      <CardContent className="flex flex-col gap-4">
        {fields.isPending ? (
          <Loading />
        ) : fields.error ? (
          <ErrorState error={fields.error} />
        ) : fields.data.length ? (
          <ul className="flex flex-col divide-y rounded-md border">
            {fields.data.map((field) => (
              <li key={field.id} className="flex flex-wrap items-center gap-2 px-3 py-2 text-sm">
                <span className="font-medium">{field.name}</span>
                <Badge>{KIND_LABEL[field.kind]}</Badge>
                {field.options.length ? <span className="text-muted-foreground">{field.options.join(", ")}</span> : null}
                <Button size="sm" variant="ghost" className="ml-auto" disabled={remove.isPending || project.is_archived} onClick={() => remove.mutate(field.id)}>
                  Delete
                </Button>
              </li>
            ))}
          </ul>
        ) : (
          <p className="text-sm text-muted-foreground">No custom fields yet.</p>
        )}
        {remove.error ? <Alert variant="destructive">{errorText(remove.error)}</Alert> : null}
        <form
          className="grid gap-3 sm:grid-cols-[minmax(0,1fr)_10rem] sm:items-start"
          onSubmit={(e) => {
            e.preventDefault();
            add.mutate();
          }}
        >
          <Field label="New field name" error={errors.name}>
            {(props) => <Input {...props} value={form.name} maxLength={60} required disabled={project.is_archived} onChange={(e) => setForm({ ...form, name: e.target.value })} />}
          </Field>
          <Field label="Kind" error={errors.kind}>
            {(props) => (
              <NativeSelect {...props} value={form.kind} onChange={(e) => setForm({ ...form, kind: e.target.value as CustomField["kind"] })}>
                {(Object.keys(KIND_LABEL) as CustomField["kind"][]).map((kind) => (
                  <option key={kind} value={kind}>
                    {KIND_LABEL[kind]}
                  </option>
                ))}
              </NativeSelect>
            )}
          </Field>
          {form.kind === "select" ? (
            <Field label="Choices" hint="Separate them with commas, for example: iOS, Android, Web" className="sm:col-span-2" error={errors.options}>
              {(props) => <Input {...props} value={form.options} onChange={(e) => setForm({ ...form, options: e.target.value })} />}
            </Field>
          ) : null}
          {add.error && !Object.keys(errors).length ? <Alert variant="destructive" className="sm:col-span-2">{errorText(add.error)}</Alert> : null}
          <div className="sm:col-span-2">
            <Button type="submit" disabled={add.isPending || project.is_archived || !form.name.trim()}>
              Add field
            </Button>
          </div>
        </form>
      </CardContent>
    </Card>
  );
}

const ACTION_LABEL: Record<WorkflowRule["action"], string> = { notify_user: "Notify a person", assign_user: "Assign it to a person", set_priority: "Set the priority" };

function describeRule(rule: WorkflowRule): string {
  const when = rule.trigger === "created" ? "When a task is created" : `When a task moves to ${rule.to_status?.name ?? "any status"}`;
  const then =
    rule.action === "set_priority"
      ? `set its priority to ${PRIORITY_LABEL[rule.action_priority ?? 3]}`
      : rule.action === "assign_user"
        ? `assign it to ${rule.action_user?.display_name ?? "someone"}`
        : `notify ${rule.action_user?.display_name ?? "someone"}`;
  return `${when}, ${then}.`;
}

export function RulesSettings() {
  const { project } = useProject();
  const queryClient = useQueryClient();
  const key = ["project", project.key, "rules"];
  const rules = useQuery({ queryKey: key, queryFn: () => apiGet<WorkflowRule[]>(`/projects/${project.key}/rules`) });
  const statuses = useStatuses(project.key);
  const members = useMembers(project.key);
  const empty = { name: "", trigger: "status_changed" as WorkflowRule["trigger"], to_status_id: "", action: "notify_user" as WorkflowRule["action"], action_user_id: "", action_priority: "1" };
  const [form, setForm] = useState(empty);
  const refresh = () => void queryClient.invalidateQueries({ queryKey: key });
  const add = useMutation({
    mutationFn: () =>
      apiPost(`/projects/${project.key}/rules`, {
        name: form.name,
        trigger: form.trigger,
        to_status_id: form.trigger === "status_changed" ? form.to_status_id || null : null,
        action: form.action,
        action_user_id: form.action === "set_priority" ? null : form.action_user_id || null,
        action_priority: form.action === "set_priority" ? Number(form.action_priority) : null,
        is_active: true,
      }),
    onSuccess: () => {
      setForm(empty);
      refresh();
    },
  });
  const toggle = useMutation({
    mutationFn: (rule: WorkflowRule) => apiPatch(`/projects/${project.key}/rules/${rule.id}`, { is_active: !rule.is_active }),
    onSuccess: refresh,
  });
  const remove = useMutation({ mutationFn: (id: string) => apiDelete(`/projects/${project.key}/rules/${id}`), onSuccess: refresh });
  const errors = fieldErrors(add.error);
  const busy = project.is_archived || toggle.isPending || remove.isPending;
  return (
    <Card>
      <CardHeader>
        <CardTitle>Rules</CardTitle>
        <p className="text-sm text-muted-foreground">A rule does one thing by itself when a task is created or changes status.</p>
      </CardHeader>
      <CardContent className="flex flex-col gap-4">
        {rules.isPending ? (
          <Loading />
        ) : rules.error ? (
          <ErrorState error={rules.error} />
        ) : rules.data.length ? (
          <ul className="flex flex-col divide-y rounded-md border">
            {rules.data.map((rule) => (
              <li key={rule.id} className="flex flex-wrap items-center gap-2 px-3 py-2 text-sm">
                <span className="min-w-0 flex-1">
                  <span className="font-medium">{rule.name}</span>
                  <span className="block text-muted-foreground">{describeRule(rule)}</span>
                </span>
                {rule.is_active ? <Badge variant="done">On</Badge> : <Badge>Off</Badge>}
                <Button size="sm" variant="outline" disabled={busy} onClick={() => toggle.mutate(rule)}>
                  {rule.is_active ? "Turn off" : "Turn on"}
                </Button>
                <Button size="sm" variant="ghost" disabled={busy} onClick={() => remove.mutate(rule.id)}>
                  Delete
                </Button>
              </li>
            ))}
          </ul>
        ) : (
          <p className="text-sm text-muted-foreground">No rules yet.</p>
        )}
        {toggle.error || remove.error ? <Alert variant="destructive">{errorText(toggle.error ?? remove.error)}</Alert> : null}
        <form
          className="grid gap-3 sm:grid-cols-2"
          onSubmit={(e) => {
            e.preventDefault();
            add.mutate();
          }}
        >
          <Field label="New rule name" className="sm:col-span-2" error={errors.name}>
            {(props) => <Input {...props} value={form.name} maxLength={120} required disabled={project.is_archived} onChange={(e) => setForm({ ...form, name: e.target.value })} />}
          </Field>
          <Field label="When" error={errors.trigger}>
            {(props) => (
              <NativeSelect {...props} value={form.trigger} onChange={(e) => setForm({ ...form, trigger: e.target.value as WorkflowRule["trigger"] })}>
                <option value="status_changed">A task changes status</option>
                <option value="created">A task is created</option>
              </NativeSelect>
            )}
          </Field>
          {form.trigger === "status_changed" ? (
            <Field label="To status" error={errors.to_status_id}>
              {(props) => (
                <NativeSelect {...props} value={form.to_status_id} onChange={(e) => setForm({ ...form, to_status_id: e.target.value })}>
                  <option value="">Any status</option>
                  {(statuses.data ?? []).map((status) => (
                    <option key={status.id} value={status.id}>
                      {status.name}
                    </option>
                  ))}
                </NativeSelect>
              )}
            </Field>
          ) : (
            <span />
          )}
          <Field label="Then" error={errors.action}>
            {(props) => (
              <NativeSelect {...props} value={form.action} onChange={(e) => setForm({ ...form, action: e.target.value as WorkflowRule["action"] })}>
                {(Object.keys(ACTION_LABEL) as WorkflowRule["action"][]).map((action) => (
                  <option key={action} value={action}>
                    {ACTION_LABEL[action]}
                  </option>
                ))}
              </NativeSelect>
            )}
          </Field>
          {form.action === "set_priority" ? (
            <Field label="Priority" error={errors.action_priority}>
              {(props) => (
                <NativeSelect {...props} value={form.action_priority} onChange={(e) => setForm({ ...form, action_priority: e.target.value })}>
                  {Object.entries(PRIORITY_LABEL).map(([value, label]) => (
                    <option key={value} value={value}>
                      {label}
                    </option>
                  ))}
                </NativeSelect>
              )}
            </Field>
          ) : (
            <Field label="Person" error={errors.action_user_id}>
              {(props) => (
                <NativeSelect {...props} value={form.action_user_id} required onChange={(e) => setForm({ ...form, action_user_id: e.target.value })}>
                  <option value="">Choose a person…</option>
                  {activePeople(members.data).map((person) => (
                    <option key={person.id} value={person.id}>
                      {person.display_name}
                    </option>
                  ))}
                </NativeSelect>
              )}
            </Field>
          )}
          {add.error && !Object.keys(errors).length ? <Alert variant="destructive" className="sm:col-span-2">{errorText(add.error)}</Alert> : null}
          <div className="sm:col-span-2">
            <Button type="submit" disabled={add.isPending || project.is_archived || !form.name.trim()}>
              Add rule
            </Button>
          </div>
        </form>
      </CardContent>
    </Card>
  );
}

/** Add every person in a team to the project in one step. */
export function AddTeamCard({ roles }: { roles: { value: Role; label: string }[] }) {
  const { project } = useProject();
  const queryClient = useQueryClient();
  const teams = useQuery({ queryKey: ["teams"], queryFn: () => apiGet<Team[]>("/teams") });
  const [team, setTeam] = useState("");
  const [role, setRole] = useState<Role>("member");
  const add = useMutation({
    mutationFn: () => apiPost<{ team: string; added: number; already_members: number }>(`/projects/${project.key}/teams/${team}/add`, { role }),
    onSuccess: () => void queryClient.invalidateQueries({ queryKey: ["project", project.key, "members"] }),
  });
  if (!teams.data?.length) return null;
  return (
    <Card>
      <CardHeader>
        <CardTitle>Add a team</CardTitle>
        <p className="text-sm text-muted-foreground">Adds everyone in the team at once. People who are already members keep their role.</p>
      </CardHeader>
      <CardContent className="flex flex-col gap-3">
        <form
          className="flex flex-col gap-3 sm:flex-row sm:items-end"
          onSubmit={(e) => {
            e.preventDefault();
            if (team) add.mutate();
          }}
        >
          <Field label="Team" className="flex-1">
            {(props) => (
              <NativeSelect {...props} value={team} disabled={project.is_archived} onChange={(e) => setTeam(e.target.value)}>
                <option value="">Choose a team…</option>
                {teams.data.map((item) => (
                  <option key={item.id} value={item.id}>
                    {item.name} ({item.members.length})
                  </option>
                ))}
              </NativeSelect>
            )}
          </Field>
          <Field label="Role for the team">
            {(props) => (
              <NativeSelect {...props} value={role} onChange={(e) => setRole(e.target.value as Role)}>
                {roles.map((option) => (
                  <option key={option.value} value={option.value}>
                    {option.label}
                  </option>
                ))}
              </NativeSelect>
            )}
          </Field>
          <Button type="submit" disabled={!team || add.isPending || project.is_archived}>
            Add team
          </Button>
        </form>
        {add.data ? (
          <Alert variant="success">
            {add.data.added} {add.data.added === 1 ? "person" : "people"} added from {add.data.team}
            {add.data.already_members ? `; ${add.data.already_members} were already members` : ""}.
          </Alert>
        ) : null}
        {add.error ? <Alert variant="destructive">{errorText(add.error)}</Alert> : null}
      </CardContent>
    </Card>
  );
}
