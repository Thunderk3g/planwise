"use client";

/** Project settings for planning: owner, group and dates; which tabs show; custom fields; rules; teams. */
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { PlusIcon, Trash2Icon, UsersIcon } from "lucide-react";
import { useState } from "react";

import { useConfirm } from "@/components/confirm-dialog";
import { CheckboxField, Field, FormSection, SwitchField } from "@/components/form";
import { PriorityIcon, StatusDot } from "@/components/issue/bits";
import { EmptyState, ErrorState } from "@/components/page";
import { MODULE_LABEL, projectQueryKey, useProject } from "@/components/project/context";
import { activePeople, useMembers, useStatuses } from "@/components/project/data";
import { RoleSelect, SettingsList, SettingsListSkeleton } from "@/components/project/settings-bits";
import { SettingsSection } from "@/components/settings";
import { Alert } from "@/components/ui/alert";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { NativeSelect } from "@/components/ui/native-select";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import { Switch } from "@/components/ui/switch";
import { apiDelete, apiGet, apiPatch, apiPost, errorText, fieldErrors } from "@/lib/api";
import { PRIORITIES, PRIORITY_LABEL } from "@/lib/issues";
import { notify } from "@/lib/notify";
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
  const save = useSaveProject();
  const errors = fieldErrors(save.error);
  const set = (patch: Partial<typeof form>) => {
    setForm((prev) => ({ ...prev, ...patch }));
  };
  return (
    <SettingsSection
      title="Plan"
      description="Who owns the project, which group it belongs to and when it runs."
      onSubmit={() => {
        save.mutate(
          {
            owner_id: form.owner_id || null,
            group_id: form.group_id || null,
            start_date: form.start_date || null,
            end_date: form.end_date || null,
            is_strict: form.is_strict,
          },
          { onSuccess: () => notify.success("Plan saved.") },
        );
      }}
      footer={
        <Button type="submit" disabled={save.isPending || project.is_archived}>
          {save.isPending ? "Saving…" : "Save plan"}
        </Button>
      }
    >
      <div className="grid gap-4 sm:grid-cols-2">
        <Field label="Owner" hint="The person who answers for this project." error={errors.owner_id}>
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
      <CheckboxField
        label="Strict project"
        hint="Task dates must fall between the project's start and end dates."
        checked={form.is_strict}
        disabled={project.is_archived}
        onCheckedChange={(is_strict) => set({ is_strict })}
      />
      {errors.is_strict ? (
        <p role="alert" className="text-sm text-destructive">
          {errors.is_strict}
        </p>
      ) : null}
      {save.error && !Object.keys(errors).length ? <Alert variant="destructive">{errorText(save.error)}</Alert> : null}
    </SettingsSection>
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
    <SettingsSection
      title="Tabs"
      description="Choose which tabs this project shows. Turning a tab off hides it for everyone; nothing is deleted. Board, About and Settings always stay."
    >
      {save.error ? <Alert variant="destructive">{errorText(save.error)}</Alert> : null}
      {keys.map((key) => (
        <SwitchField
          key={key}
          label={MODULE_LABEL[key]}
          hint={MODULE_HINT[key]}
          checked={project.modules?.[key] !== false}
          disabled={project.is_archived || save.isPending}
          onCheckedChange={(checked) =>
            save.mutate(
              { modules: { [key]: checked } },
              { onSuccess: () => notify.success(`${MODULE_LABEL[key]} tab ${checked ? "shown" : "hidden"}.`, { id: "project-tabs" }) },
            )
          }
        />
      ))}
    </SettingsSection>
  );
}

const KIND_LABEL: Record<CustomField["kind"], string> = { text: "Text", number: "Number", date: "Date", select: "Pick list" };

export function FieldsSettings() {
  const { project } = useProject();
  const queryClient = useQueryClient();
  const confirm = useConfirm();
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
      notify.success("Field added.");
    },
  });
  const remove = useMutation({ mutationFn: (id: string) => apiDelete(`/projects/${project.key}/fields/${id}`), onSuccess: refresh });
  const errors = fieldErrors(add.error);
  return (
    <SettingsSection
      title="Custom fields"
      description="Extra details shown on every task in this project, such as a cost or a platform."
    >
      {fields.isPending ? (
        <SettingsListSkeleton label="Loading the custom fields" />
      ) : fields.error ? (
        <ErrorState error={fields.error} onRetry={() => void fields.refetch()} />
      ) : fields.data.length ? (
        <SettingsList aria-label="Custom fields">
          {fields.data.map((field) => (
            <li key={field.id} className="flex flex-wrap items-center gap-2 px-3 py-2 text-sm">
              <span className="font-medium">{field.name}</span>
              <Badge variant="outline">{KIND_LABEL[field.kind]}</Badge>
              {field.options.length ? <span className="min-w-0 text-muted-foreground">{field.options.join(", ")}</span> : null}
              <Button
                size="sm"
                variant="ghost"
                className="ml-auto text-destructive hover:text-destructive"
                aria-label={`Delete the field ${field.name}`}
                disabled={remove.isPending || project.is_archived}
                onClick={async () => {
                  const ok = await confirm({
                    title: `Delete the field “${field.name}”?`,
                    description: "The field and what people entered in it are removed from every task in this project. This cannot be undone.",
                    confirmLabel: "Delete",
                    destructive: true,
                  });
                  if (ok) remove.mutate(field.id, { onSuccess: () => notify.success("Field deleted.") });
                }}
              >
                <Trash2Icon aria-hidden />
                Delete
              </Button>
            </li>
          ))}
        </SettingsList>
      ) : (
        <EmptyState compact headingLevel="h3" title="No custom fields yet">
          Add one below, for example “Cost” as a number or “Platform” as a pick list.
        </EmptyState>
      )}
      {remove.error ? <Alert variant="destructive">{errorText(remove.error)}</Alert> : null}
      <form
        className="border-t pt-4"
        onSubmit={(e) => {
          e.preventDefault();
          add.mutate();
        }}
      >
        <FormSection title="Add a custom field">
          <div className="grid gap-4 sm:grid-cols-[minmax(0,1fr)_10rem] sm:items-start">
            <Field label="New field name" error={errors.name}>
              {(props) => <Input {...props} value={form.name} maxLength={60} required disabled={project.is_archived} onChange={(e) => setForm({ ...form, name: e.target.value })} />}
            </Field>
            <Field label="Kind" error={errors.kind}>
              {(props) => (
                <Select value={form.kind} onValueChange={(kind) => setForm({ ...form, kind: kind as CustomField["kind"] })}>
                  <SelectTrigger {...props}>
                    <SelectValue />
                  </SelectTrigger>
                  <SelectContent>
                    {(Object.keys(KIND_LABEL) as CustomField["kind"][]).map((kind) => (
                      <SelectItem key={kind} value={kind}>
                        {KIND_LABEL[kind]}
                      </SelectItem>
                    ))}
                  </SelectContent>
                </Select>
              )}
            </Field>
            {form.kind === "select" ? (
              <Field label="Choices" hint="Separate them with commas, for example: iOS, Android, Web" className="sm:col-span-2" error={errors.options}>
                {(props) => <Input {...props} value={form.options} onChange={(e) => setForm({ ...form, options: e.target.value })} />}
              </Field>
            ) : null}
          </div>
          {add.error && !Object.keys(errors).length ? <Alert variant="destructive">{errorText(add.error)}</Alert> : null}
          <div>
            <Button type="submit" disabled={add.isPending || project.is_archived || !form.name.trim()}>
              <PlusIcon aria-hidden />
              {add.isPending ? "Adding…" : "Add field"}
            </Button>
          </div>
        </FormSection>
      </form>
    </SettingsSection>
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

// A Radix Select item cannot have an empty value, so "any status" gets a stand-in.
const ANY_STATUS = "__any__";

export function RulesSettings() {
  const { project } = useProject();
  const queryClient = useQueryClient();
  const confirm = useConfirm();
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
      notify.success("Rule added.");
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
    <SettingsSection
      title="Rules"
      description="A rule does one thing by itself when a task is created or changes status."
    >
      {rules.isPending ? (
        <SettingsListSkeleton label="Loading the rules" />
      ) : rules.error ? (
        <ErrorState error={rules.error} onRetry={() => void rules.refetch()} />
      ) : rules.data.length ? (
        <SettingsList aria-label="Rules">
          {rules.data.map((rule) => (
            <li key={rule.id} className="flex flex-wrap items-center gap-x-3 gap-y-2 px-3 py-2.5 text-sm">
              <span className="min-w-48 flex-1">
                <span className="font-medium">{rule.name}</span>
                <span className="block text-muted-foreground">{describeRule(rule)}</span>
              </span>
              <span className="flex items-center gap-2">
                <Switch
                  aria-label={`Run the rule ${rule.name}`}
                  checked={rule.is_active}
                  disabled={busy}
                  onCheckedChange={() =>
                    toggle.mutate(rule, { onSuccess: () => notify.success(rule.is_active ? "Rule turned off." : "Rule turned on.") })
                  }
                />
                <span aria-hidden className="w-6 text-muted-foreground">
                  {rule.is_active ? "On" : "Off"}
                </span>
                <Button
                  size="sm"
                  variant="ghost"
                  className="text-destructive hover:text-destructive"
                  aria-label={`Delete the rule ${rule.name}`}
                  disabled={busy}
                  onClick={async () => {
                    const ok = await confirm({
                      title: `Delete the rule “${rule.name}”?`,
                      description: "It stops running. Tasks it has already changed stay as they are.",
                      confirmLabel: "Delete",
                      destructive: true,
                    });
                    if (ok) remove.mutate(rule.id, { onSuccess: () => notify.success("Rule deleted.") });
                  }}
                >
                  <Trash2Icon aria-hidden />
                  Delete
                </Button>
              </span>
            </li>
          ))}
        </SettingsList>
      ) : (
        <EmptyState compact headingLevel="h3" title="No rules yet">
          Add one below, for example: when a task moves to Done, notify the project owner.
        </EmptyState>
      )}
      {toggle.error || remove.error ? <Alert variant="destructive">{errorText(toggle.error ?? remove.error)}</Alert> : null}
      <form
        className="border-t pt-4"
        onSubmit={(e) => {
          e.preventDefault();
          add.mutate();
        }}
      >
        <FormSection title="Add a rule">
          <div className="grid gap-4 sm:grid-cols-2">
            <Field label="New rule name" hint="For example: Tell Sita when a task is done" className="sm:col-span-2" error={errors.name}>
              {(props) => <Input {...props} value={form.name} maxLength={120} required disabled={project.is_archived} onChange={(e) => setForm({ ...form, name: e.target.value })} />}
            </Field>
            <Field label="When" error={errors.trigger}>
              {(props) => (
                <Select value={form.trigger} onValueChange={(trigger) => setForm({ ...form, trigger: trigger as WorkflowRule["trigger"] })}>
                  <SelectTrigger {...props}>
                    <SelectValue />
                  </SelectTrigger>
                  <SelectContent>
                    <SelectItem value="status_changed">A task changes status</SelectItem>
                    <SelectItem value="created">A task is created</SelectItem>
                  </SelectContent>
                </Select>
              )}
            </Field>
            {form.trigger === "status_changed" ? (
              <Field label="To status" error={errors.to_status_id}>
                {(props) => (
                  <Select
                    value={form.to_status_id || ANY_STATUS}
                    onValueChange={(status) => setForm({ ...form, to_status_id: status === ANY_STATUS ? "" : status })}
                  >
                    <SelectTrigger {...props}>
                      <SelectValue />
                    </SelectTrigger>
                    <SelectContent>
                      <SelectItem value={ANY_STATUS}>Any status</SelectItem>
                      {(statuses.data ?? []).map((status) => (
                        <SelectItem key={status.id} value={status.id}>
                          <StatusDot category={status.category} />
                          {status.name}
                        </SelectItem>
                      ))}
                    </SelectContent>
                  </Select>
                )}
              </Field>
            ) : (
              <span className="hidden sm:block" />
            )}
            <Field label="Then" error={errors.action}>
              {(props) => (
                <Select value={form.action} onValueChange={(action) => setForm({ ...form, action: action as WorkflowRule["action"] })}>
                  <SelectTrigger {...props}>
                    <SelectValue />
                  </SelectTrigger>
                  <SelectContent>
                    {(Object.keys(ACTION_LABEL) as WorkflowRule["action"][]).map((action) => (
                      <SelectItem key={action} value={action}>
                        {ACTION_LABEL[action]}
                      </SelectItem>
                    ))}
                  </SelectContent>
                </Select>
              )}
            </Field>
            {form.action === "set_priority" ? (
              <Field label="Priority" error={errors.action_priority}>
                {(props) => (
                  <Select value={form.action_priority} onValueChange={(action_priority) => setForm({ ...form, action_priority })}>
                    <SelectTrigger {...props}>
                      <SelectValue />
                    </SelectTrigger>
                    <SelectContent>
                      {PRIORITIES.map((priority) => (
                        <SelectItem key={priority.value} value={String(priority.value)}>
                          <PriorityIcon priority={priority.value} decorative />
                          {priority.label}
                        </SelectItem>
                      ))}
                    </SelectContent>
                  </Select>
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
          </div>
          {add.error && !Object.keys(errors).length ? <Alert variant="destructive">{errorText(add.error)}</Alert> : null}
          <div>
            <Button type="submit" disabled={add.isPending || project.is_archived || !form.name.trim()}>
              <PlusIcon aria-hidden />
              {add.isPending ? "Adding…" : "Add rule"}
            </Button>
          </div>
        </FormSection>
      </form>
    </SettingsSection>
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
    <SettingsSection
      title="Add a team"
      description="Adds everyone in the team at once. People who are already members keep their role."
      onSubmit={() => {
        if (team) {
          add.mutate(undefined, {
            onSuccess: (data) =>
              notify.success(
                `${data.added} ${data.added === 1 ? "person" : "people"} added from ${data.team}${data.already_members ? `; ${data.already_members} were already members` : ""}.`,
              ),
          });
        }
      }}
      footer={
        <Button type="submit" variant="outline" disabled={!team || add.isPending || project.is_archived}>
          <UsersIcon aria-hidden />
          {add.isPending ? "Adding…" : "Add team"}
        </Button>
      }
    >
      <div className="grid gap-4 sm:grid-cols-[minmax(0,1fr)_12rem]">
        <Field label="Team">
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
          {(props) => <RoleSelect {...props} value={role} onValueChange={setRole} roles={roles} />}
        </Field>
      </div>
      {add.error ? <Alert variant="destructive">{errorText(add.error)}</Alert> : null}
    </SettingsSection>
  );
}
