"use client";

import { useMutation, useQueryClient } from "@tanstack/react-query";
import { PlusIcon } from "lucide-react";
import Link from "next/link";
import { useState } from "react";

import { useConfirm } from "@/components/confirm-dialog";
import { DataTable } from "@/components/data-table";
import { CheckboxField, Field, FormActions, FormSection, SwitchField } from "@/components/form";
import { PriorityLabel } from "@/components/issue/bits";
import { PrioritySelect } from "@/components/issue/fields";
import { MarkdownEditor } from "@/components/markdown-editor";
import { Modal } from "@/components/modal";
import { CardSkeleton, EmptyState, ErrorState, ListSkeleton } from "@/components/page";
import { projectQueryKey, useProject } from "@/components/project/context";
import { useMembers } from "@/components/project/data";
import { SettingsLayout, SettingsSection } from "@/components/settings";
import { LevelBadge, LevelSelect } from "@/components/tickets/bits";
import { serviceDeskKey, useServiceDesk } from "@/components/tickets/desk-data";
import { Alert } from "@/components/ui/alert";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { NativeSelect } from "@/components/ui/native-select";
import { Table, TableBody, TableCaption, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table";
import { Textarea } from "@/components/ui/textarea";
import { apiDelete, apiPatch, apiPost, errorText, fieldErrors } from "@/lib/api";
import { notify } from "@/lib/notify";
import { SUPPORT_LEVELS } from "@/lib/tickets";
import type { LevelSla, RequestType, ServiceDesk, SupportLevel } from "@/lib/types";

/** Project settings: turn the project into a help desk and set up its request types. */
export function ServiceDeskSettings() {
  const { project } = useProject();
  const desk = useServiceDesk(project.key);
  if (desk.isPending) {
    return (
      <SettingsLayout className="max-w-4xl">
        <CardSkeleton lines={4} />
        <CardSkeleton lines={3} />
      </SettingsLayout>
    );
  }
  if (desk.error) return <ErrorState error={desk.error} onRetry={() => void desk.refetch()} />;
  return (
    <SettingsLayout className="max-w-4xl">
      <DeskCard desk={desk.data} />
      <RequestTypesCard desk={desk.data} />
      <LevelsCard desk={desk.data} />
      <EscalationCard desk={desk.data} />
    </SettingsLayout>
  );
}

function useRefreshDesk() {
  const { project } = useProject();
  const queryClient = useQueryClient();
  return () => {
    void queryClient.invalidateQueries({ queryKey: serviceDeskKey(project.key) });
    void queryClient.invalidateQueries({ queryKey: projectQueryKey(project.key) });
    void queryClient.invalidateQueries({ queryKey: ["portal"] });
  };
}

function DeskCard({ desk }: { desk: ServiceDesk }) {
  const { project } = useProject();
  const refresh = useRefreshDesk();
  const queryClient = useQueryClient();
  const [intro, setIntro] = useState(desk.portal_intro);
  const save = useMutation({
    mutationFn: (changes: { enabled?: boolean; portal_intro?: string }) =>
      apiPatch<ServiceDesk>(`/projects/${encodeURIComponent(project.key)}/service-desk`, changes),
    onSuccess: (next, changes) => {
      queryClient.setQueryData(serviceDeskKey(project.key), next);
      notify.success(changes.portal_intro !== undefined ? "Introduction saved." : next.enabled ? "The help portal is on for this project." : "The help portal is off for this project.");
      refresh();
    },
  });
  const errors = fieldErrors(save.error);
  const activeTypes = desk.request_types.filter((t) => t.is_active).length;

  return (
    <SettingsSection
      title="Help portal"
      description="Everyone with a Planwise sign-in can raise a request with this team in the help portal. Each request becomes an item in this project, and the Queue tab lists them with their SLA targets."
      onSubmit={() => save.mutate({ portal_intro: intro })}
      footer={
        <Button type="submit" disabled={project.is_archived || save.isPending || intro === desk.portal_intro}>
          {save.isPending && save.variables?.portal_intro !== undefined ? "Saving…" : "Save introduction"}
        </Button>
      }
    >
      <SwitchField
        label="Take requests through the help portal"
        hint="Turning this off hides the desk from the portal. Existing tickets stay here and requesters can still follow them."
        checked={desk.enabled}
        disabled={project.is_archived || save.isPending}
        onCheckedChange={(enabled) => save.mutate({ enabled })}
      />
      {desk.enabled && activeTypes === 0 ? (
        <Alert variant="warning">The desk only shows in the portal once it has at least one active request type. Add one below.</Alert>
      ) : null}
      {desk.enabled ? (
        <p className="text-sm">
          Agents work tickets in the{" "}
          <Link href={`/p/${project.key}/queue`} className="font-medium text-primary underline">
            Queue
          </Link>
          .
        </p>
      ) : null}
      <div className="flex flex-col gap-1.5">
        <span aria-hidden className="text-sm leading-snug font-medium">
          Introduction shown in the portal
        </span>
        <MarkdownEditor
          label="Introduction shown in the portal"
          value={intro}
          onChange={setIntro}
          rows={4}
          disabled={project.is_archived}
          placeholder="For example: We look after laptops, phones, accounts and access. Urgent? Call extension 100."
        />
        {errors.portal_intro ? (
          <p role="alert" className="text-sm text-destructive">
            {errors.portal_intro}
          </p>
        ) : (
          <p className="text-sm text-muted-foreground">People read this above the desk&apos;s request types. Up to 5000 characters.</p>
        )}
      </div>
      {save.error && !errors.portal_intro ? <Alert variant="destructive">{errorText(save.error)}</Alert> : null}
    </SettingsSection>
  );
}

type LevelForm = Record<SupportLevel, { first_response_hours: string; resolution_hours: string }>;

function toLevelForm(levels: LevelSla[] | undefined): LevelForm {
  const form = {} as LevelForm;
  for (const level of SUPPORT_LEVELS) {
    const row = levels?.find((l) => l.level === level);
    form[level] = {
      first_response_hours: row?.first_response_hours ? String(row.first_response_hours) : "",
      resolution_hours: row?.resolution_hours ? String(row.resolution_hours) : "",
    };
  }
  return form;
}

/** SLA targets per support level (docs/support-operations.md 2). */
function LevelsCard({ desk }: { desk: ServiceDesk }) {
  const { project } = useProject();
  const queryClient = useQueryClient();
  const initial = toLevelForm(desk.levels);
  const [form, setForm] = useState<LevelForm>(initial);
  const save = useMutation({
    mutationFn: () =>
      apiPatch<ServiceDesk>(`/projects/${encodeURIComponent(project.key)}/service-desk`, {
        levels: SUPPORT_LEVELS.map((level) => ({
          level,
          first_response_hours: hours(form[level].first_response_hours),
          resolution_hours: hours(form[level].resolution_hours),
        })),
      }),
    onSuccess: (next) => {
      queryClient.setQueryData(serviceDeskKey(project.key), next);
      setForm(toLevelForm(next.levels));
      notify.success("Support levels saved.");
    },
  });
  const errors = fieldErrors(save.error);
  const fieldProblem = errors.levels ?? errors.first_response_hours ?? errors.resolution_hours ?? errors.level;
  const changed = JSON.stringify(form) !== JSON.stringify(initial);
  const set = (level: SupportLevel, field: "first_response_hours" | "resolution_hours", value: string) => {
    setForm({ ...form, [level]: { ...form[level], [field]: value } });
  };

  return (
    <SettingsSection
      title="Support levels"
      description="Every ticket has a level: L1, L2 or L3. Hours set here are the SLA targets for tickets at that level, in calendar hours from when the ticket was raised. Leave a box empty to use the request type's hours instead."
      onSubmit={() => save.mutate()}
      footer={
        <Button type="submit" disabled={project.is_archived || save.isPending || !changed}>
          {save.isPending ? "Saving…" : "Save levels"}
        </Button>
      }
    >
      <div className="min-w-0 overflow-hidden rounded-lg border">
        <Table>
          <TableCaption className="sr-only">SLA targets per support level, in hours</TableCaption>
          <TableHeader className="bg-muted/50">
            <TableRow className="hover:bg-transparent">
              <TableHead className="w-16 px-3">Level</TableHead>
              <TableHead className="px-3 whitespace-normal">First response within (hours)</TableHead>
              <TableHead className="px-3 whitespace-normal">Resolve within (hours)</TableHead>
            </TableRow>
          </TableHeader>
          <TableBody>
            {SUPPORT_LEVELS.map((level) => (
              <TableRow key={level} className="hover:bg-transparent">
                <th scope="row" className="px-3 py-2 text-left align-middle font-medium">
                  {level}
                </th>
                <TableCell className="px-3 py-2">
                  <Input
                    type="number"
                    min={1}
                    max={8760}
                    step={1}
                    className="w-full max-w-32 min-w-20"
                    aria-label={`${level} first response within (hours)`}
                    placeholder="No target"
                    disabled={project.is_archived}
                    value={form[level].first_response_hours}
                    onChange={(e) => set(level, "first_response_hours", e.target.value)}
                  />
                </TableCell>
                <TableCell className="px-3 py-2">
                  <Input
                    type="number"
                    min={1}
                    max={8760}
                    step={1}
                    className="w-full max-w-32 min-w-20"
                    aria-label={`${level} resolve within (hours)`}
                    placeholder="No target"
                    disabled={project.is_archived}
                    value={form[level].resolution_hours}
                    onChange={(e) => set(level, "resolution_hours", e.target.value)}
                  />
                </TableCell>
              </TableRow>
            ))}
          </TableBody>
        </Table>
      </div>
      <p className="text-sm text-muted-foreground">
        Changing these hours applies to tickets raised from now on, and to tickets whose level an agent changes.
      </p>
      {fieldProblem ? <Alert variant="destructive">{fieldProblem}</Alert> : save.error ? <Alert variant="destructive">{errorText(save.error)}</Alert> : null}
    </SettingsSection>
  );
}

/** Senior people told when a ticket misses a target (docs/support-operations.md 4). */
function EscalationCard({ desk }: { desk: ServiceDesk }) {
  const { project } = useProject();
  const queryClient = useQueryClient();
  const members = useMembers(project.key);
  const current = desk.escalation_contacts ?? [];
  const [chosen, setChosen] = useState<Set<string>>(() => new Set(current.map((u) => u.id)));
  const save = useMutation({
    mutationFn: () =>
      apiPatch<ServiceDesk>(`/projects/${encodeURIComponent(project.key)}/service-desk`, { escalation_user_ids: [...chosen] }),
    onSuccess: (next) => {
      queryClient.setQueryData(serviceDeskKey(project.key), next);
      setChosen(new Set((next.escalation_contacts ?? []).map((u) => u.id)));
      notify.success("Escalation contacts saved.");
    },
  });
  const errors = fieldErrors(save.error);
  const staff = (members.data ?? []).filter((m) => m.user.is_active).map((m) => ({ id: m.user.id, display_name: m.user.display_name }));
  // Contacts who are not (or no longer) members, such as global admins, stay listed so they can be removed.
  const others = current.filter((u) => !staff.some((m) => m.id === u.id));
  const people = [...staff, ...others.map((u) => ({ id: u.id, display_name: `${u.display_name} (not a member)` }))];
  const changed = chosen.size !== current.length || current.some((u) => !chosen.has(u.id));

  return (
    <SettingsSection
      title="Escalation contacts"
      description="Senior people told when a ticket misses its first response or resolution target, as well as the assignee (or the project admins when nobody is assigned). Choose from this project's members."
      onSubmit={() => save.mutate()}
      footer={
        <Button type="submit" disabled={project.is_archived || save.isPending || !changed}>
          {save.isPending ? "Saving…" : "Save contacts"}
        </Button>
      }
    >
      {members.isPending ? (
        <ListSkeleton rows={3} />
      ) : members.error ? (
        <ErrorState error={members.error} onRetry={() => void members.refetch()} />
      ) : people.length === 0 ? (
        <p className="text-sm text-muted-foreground">This project has no active members. Add members first, in the Members tab.</p>
      ) : (
        <FormSection title="Tell these people" className="[&>legend]:sr-only">
          <div className="grid gap-x-4 gap-y-3 sm:grid-cols-2">
            {people.map((person) => (
              <CheckboxField
                key={person.id}
                label={person.display_name}
                disabled={project.is_archived}
                checked={chosen.has(person.id)}
                onCheckedChange={(checked) => {
                  const next = new Set(chosen);
                  if (checked) next.add(person.id);
                  else next.delete(person.id);
                  setChosen(next);
                }}
              />
            ))}
          </div>
        </FormSection>
      )}
      {errors.escalation_user_ids ? (
        <Alert variant="destructive">{errors.escalation_user_ids}</Alert>
      ) : save.error ? (
        <Alert variant="destructive">{errorText(save.error)}</Alert>
      ) : null}
    </SettingsSection>
  );
}

function slaSummary(type: RequestType): string {
  const parts = [
    type.first_response_hours ? `respond in ${type.first_response_hours} h` : null,
    type.resolution_hours ? `resolve in ${type.resolution_hours} h` : null,
  ].filter(Boolean);
  return parts.length ? parts.join(", ") : "No SLA";
}

function RequestTypesCard({ desk }: { desk: ServiceDesk }) {
  const { project } = useProject();
  const refresh = useRefreshDesk();
  const confirm = useConfirm();
  const [editing, setEditing] = useState<RequestType | "new" | null>(null);
  const deactivate = useMutation({
    mutationFn: (type: RequestType) => apiDelete(`/projects/${encodeURIComponent(project.key)}/request-types/${encodeURIComponent(type.id)}`),
    onSuccess: (_data, type) => {
      refresh();
      notify.success(`${type.name} deactivated.`);
    },
  });
  const reactivate = useMutation({
    mutationFn: (type: RequestType) => apiPatch(`/projects/${encodeURIComponent(project.key)}/request-types/${encodeURIComponent(type.id)}`, { is_active: true }),
    onSuccess: (_data, type) => {
      refresh();
      notify.success(`${type.name} reactivated.`);
    },
  });
  const busy = project.is_archived || deactivate.isPending || reactivate.isPending;
  const types = [...desk.request_types].sort((a, b) => Number(b.is_active) - Number(a.is_active) || a.position - b.position);

  const addButton = (
    <Button variant="outline" disabled={project.is_archived} onClick={() => setEditing("new")}>
      <PlusIcon aria-hidden />
      Add request type
    </Button>
  );

  return (
    <SettingsSection
      title="Request types"
      description="The kinds of request people choose from in the portal. Each sets a priority, a level, who gets the ticket and optional SLA targets in calendar hours."
      action={types.length ? addButton : null}
    >
      {deactivate.error || reactivate.error ? <Alert variant="destructive">{errorText(deactivate.error ?? reactivate.error)}</Alert> : null}
      <DataTable
        caption="Request types of this help desk, active ones first"
        rows={types}
        rowKey={(type) => type.id}
        columns={[
          {
            key: "name",
            header: "Name",
            rowHeader: true,
            cell: (type) => (
              <div className="flex min-w-0 flex-col gap-0.5">
                <span className="flex flex-wrap items-center gap-1.5 font-medium">
                  {type.name}
                  {type.is_active ? null : <Badge variant="warning">Inactive</Badge>}
                </span>
                {type.description ? <span className="text-sm break-words text-muted-foreground">{type.description}</span> : null}
                <span className="text-xs text-muted-foreground md:hidden">{slaSummary(type)}</span>
              </div>
            ),
          },
          {
            key: "sla",
            header: "SLA",
            hideBelow: "md",
            cell: (type) =>
              type.first_response_hours || type.resolution_hours ? (
                <div className="flex flex-col text-sm">
                  {type.first_response_hours ? <span>Respond in {type.first_response_hours} h</span> : null}
                  {type.resolution_hours ? <span>Resolve in {type.resolution_hours} h</span> : null}
                </div>
              ) : (
                <span className="text-muted-foreground">No SLA</span>
              ),
          },
          { key: "level", header: "Level", hideBelow: "sm", cell: (type) => <LevelBadge level={type.default_level ?? "L1"} /> },
          { key: "priority", header: "Priority", hideBelow: "lg", cell: (type) => <PriorityLabel priority={type.default_priority} /> },
          {
            key: "assignee",
            header: "Goes to",
            hideBelow: "md",
            cell: (type) => type.default_assignee?.display_name ?? <span className="text-muted-foreground">The queue</span>,
          },
          { key: "open", header: "Open", align: "right", cell: (type) => type.open_tickets },
        ]}
        rowActions={(type) => ({
          label: `Actions for ${type.name}`,
          actions: [
            { label: "Edit", disabled: busy, onSelect: () => setEditing(type) },
            type.is_active
              ? {
                  label: "Deactivate",
                  disabled: busy,
                  onSelect: async () => {
                    const ok = await confirm({
                      title: `Deactivate ${type.name}?`,
                      description: "People can no longer choose it in the help portal. Tickets already raised keep it, and you can reactivate it later.",
                      confirmLabel: "Deactivate",
                    });
                    if (ok) deactivate.mutate(type);
                  },
                }
              : { label: "Reactivate", disabled: busy, onSelect: () => reactivate.mutate(type) },
          ],
        })}
        empty={
          <EmptyState compact headingLevel="h3" title="No request types yet" action={addButton}>
            Add one for each kind of request the team takes, for example “Laptop problem” or “Access request”.
          </EmptyState>
        }
      />
      <RequestTypeDialog
        key={editing === null ? "closed" : editing === "new" ? "new" : editing.id}
        type={editing}
        onClose={() => setEditing(null)}
        onSaved={() => {
          setEditing(null);
          refresh();
        }}
      />
    </SettingsSection>
  );
}

type Form = {
  name: string;
  description: string;
  form_hint: string;
  default_priority: number;
  first_response_hours: string;
  resolution_hours: string;
  default_assignee_id: string;
  default_level: SupportLevel;
};

function toForm(type: RequestType | null): Form {
  return {
    name: type?.name ?? "",
    description: type?.description ?? "",
    form_hint: type?.form_hint ?? "",
    default_priority: type?.default_priority ?? 3,
    first_response_hours: type?.first_response_hours ? String(type.first_response_hours) : "",
    resolution_hours: type?.resolution_hours ? String(type.resolution_hours) : "",
    default_assignee_id: type?.default_assignee?.id ?? "",
    default_level: type?.default_level ?? "L1",
  };
}

function hours(value: string): number | null {
  return value.trim() === "" ? null : Number(value);
}

function RequestTypeDialog({
  type,
  onClose,
  onSaved,
}: {
  type: RequestType | "new" | null;
  onClose: () => void;
  onSaved: () => void;
}) {
  const { project } = useProject();
  const members = useMembers(project.key, type !== null);
  const existing = type !== null && type !== "new" ? type : null;
  const [form, setForm] = useState<Form>(() => toForm(existing));
  const save = useMutation({
    mutationFn: () => {
      const body = {
        name: form.name,
        description: form.description,
        form_hint: form.form_hint,
        default_priority: form.default_priority,
        first_response_hours: hours(form.first_response_hours),
        resolution_hours: hours(form.resolution_hours),
        default_assignee_id: form.default_assignee_id || null,
        default_level: form.default_level,
      };
      return existing
        ? apiPatch<RequestType>(`/projects/${encodeURIComponent(project.key)}/request-types/${encodeURIComponent(existing.id)}`, body)
        : apiPost<RequestType>(`/projects/${encodeURIComponent(project.key)}/request-types`, body);
    },
    onSuccess: (saved) => {
      onSaved();
      notify.success(existing ? `${saved.name} saved.` : `${saved.name} added.`);
    },
  });
  const errors = fieldErrors(save.error);
  const shown = new Set(["name", "description", "form_hint", "default_priority", "first_response_hours", "resolution_hours", "default_assignee_id", "default_level"]);
  const otherError = save.error && !Object.keys(errors).some((field) => shown.has(field));
  // Only people who can edit can take tickets (docs/ticketing.md).
  const agents = (members.data ?? []).filter((m) => m.user.is_active && (m.role === "member" || m.role === "admin"));
  const currentMissing = existing?.default_assignee && !agents.some((m) => m.user.id === existing.default_assignee!.id);

  return (
    <Modal
      open={type !== null}
      onClose={onClose}
      size="lg"
      title={existing ? `Edit ${existing.name}` : "Add a request type"}
      description="People see the name and the short description in the help portal."
    >
      <form
        className="flex flex-col gap-5"
        onSubmit={(e) => {
          e.preventDefault();
          save.mutate();
        }}
      >
        <FormSection title="What people see">
          <Field label="Name" hint="For example: Laptop problem" error={errors.name}>
            {(props) => <Input {...props} value={form.name} maxLength={80} required autoFocus onChange={(e) => setForm({ ...form, name: e.target.value })} />}
          </Field>
          <Field label="Short description" optional hint="One line under the name that says when to choose it." error={errors.description}>
            {(props) => <Input {...props} value={form.description} maxLength={500} onChange={(e) => setForm({ ...form, description: e.target.value })} />}
          </Field>
          <Field
            label="Guidance on the form"
            optional
            hint="Shown above the details box, for example what to include. You can use Markdown."
            error={errors.form_hint}
          >
            {(props) => <Textarea {...props} value={form.form_hint} maxLength={2000} rows={3} onChange={(e) => setForm({ ...form, form_hint: e.target.value })} />}
          </Field>
        </FormSection>
        <FormSection title="What a new ticket starts with">
          <div className="grid gap-4 sm:grid-cols-2">
            <Field label="Priority" error={errors.default_priority}>
              {(props) => <PrioritySelect {...props} value={form.default_priority} onChange={(default_priority) => setForm({ ...form, default_priority })} />}
            </Field>
            <Field label="Level" error={errors.default_level}>
              {(props) => <LevelSelect {...props} value={form.default_level} onChange={(default_level) => setForm({ ...form, default_level })} />}
            </Field>
            <Field label="Assign new tickets to" className="sm:col-span-2" error={errors.default_assignee_id}>
              {(props) => (
                <NativeSelect {...props} value={form.default_assignee_id} onChange={(e) => setForm({ ...form, default_assignee_id: e.target.value })}>
                  <option value="">Nobody (the queue)</option>
                  {currentMissing && existing?.default_assignee ? (
                    <option value={existing.default_assignee.id}>{existing.default_assignee.display_name} (can no longer take tickets)</option>
                  ) : null}
                  {agents.map((m) => (
                    <option key={m.user.id} value={m.user.id}>
                      {m.user.display_name}
                    </option>
                  ))}
                </NativeSelect>
              )}
            </Field>
          </div>
        </FormSection>
        <FormSection title="SLA targets" description="Calendar hours from when the ticket is raised. A support level's own hours, when set, win over these.">
          <div className="grid gap-4 sm:grid-cols-2">
            <Field label="First response within (hours)" optional hint="Leave empty for no target." error={errors.first_response_hours}>
              {(props) => (
                <Input
                  {...props}
                  type="number"
                  min={1}
                  max={8760}
                  value={form.first_response_hours}
                  onChange={(e) => setForm({ ...form, first_response_hours: e.target.value })}
                />
              )}
            </Field>
            <Field label="Resolve within (hours)" optional hint="Leave empty for no target." error={errors.resolution_hours}>
              {(props) => (
                <Input
                  {...props}
                  type="number"
                  min={1}
                  max={8760}
                  value={form.resolution_hours}
                  onChange={(e) => setForm({ ...form, resolution_hours: e.target.value })}
                />
              )}
            </Field>
          </div>
        </FormSection>
        {otherError ? <Alert variant="destructive">{errorText(save.error)}</Alert> : null}
        <FormActions>
          <Button variant="ghost" onClick={onClose}>
            Cancel
          </Button>
          <Button type="submit" disabled={save.isPending || !form.name.trim()}>
            {save.isPending ? "Saving…" : existing ? "Save" : "Add request type"}
          </Button>
        </FormActions>
      </form>
    </Modal>
  );
}
