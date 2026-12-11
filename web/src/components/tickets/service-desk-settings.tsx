"use client";

import { useMutation, useQueryClient } from "@tanstack/react-query";
import Link from "next/link";
import { useState } from "react";

import { PrioritySelect } from "@/components/issue/fields";
import { MarkdownEditor } from "@/components/markdown-editor";
import { ErrorState, Loading } from "@/components/page";
import { projectQueryKey, useProject } from "@/components/project/context";
import { useMembers } from "@/components/project/data";
import { serviceDeskKey, useServiceDesk } from "@/components/tickets/desk-data";
import { Alert } from "@/components/ui/alert";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import { Modal } from "@/components/modal";
import { Field } from "@/components/form";
import { Input } from "@/components/ui/input";
import { NativeSelect } from "@/components/ui/native-select";
import { Textarea } from "@/components/ui/textarea";
import { apiDelete, apiPatch, apiPost, errorText, fieldErrors } from "@/lib/api";
import { PRIORITY_LABEL } from "@/lib/issues";
import { SUPPORT_LEVELS } from "@/lib/tickets";
import type { LevelSla, RequestType, ServiceDesk, SupportLevel } from "@/lib/types";

/** Project settings: turn the project into a help desk and set up its request types. */
export function ServiceDeskSettings() {
  const { project } = useProject();
  const desk = useServiceDesk(project.key);
  if (desk.isPending) return <Loading />;
  if (desk.error) return <ErrorState error={desk.error} />;
  return (
    <div className="flex flex-col gap-4">
      <DeskCard desk={desk.data} />
      <LevelsCard desk={desk.data} />
      <EscalationCard desk={desk.data} />
      <RequestTypesCard desk={desk.data} />
    </div>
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
  const [saved, setSaved] = useState(false);
  const save = useMutation({
    mutationFn: (changes: { enabled?: boolean; portal_intro?: string }) =>
      apiPatch<ServiceDesk>(`/projects/${encodeURIComponent(project.key)}/service-desk`, changes),
    onSuccess: (next, changes) => {
      queryClient.setQueryData(serviceDeskKey(project.key), next);
      if (changes.portal_intro !== undefined) setSaved(true);
      refresh();
    },
  });
  const errors = fieldErrors(save.error);
  const activeTypes = desk.request_types.filter((t) => t.is_active).length;

  return (
    <Card>
      <CardHeader>
        <CardTitle>Help portal</CardTitle>
        <p className="text-sm text-muted-foreground">
          Everyone with a Planwise sign-in can raise a request with this team in the help portal. Each request becomes an
          item in this project, and the Queue tab lists them with their SLA targets.
        </p>
      </CardHeader>
      <CardContent className="flex flex-col gap-4">
        <label className="flex items-start gap-3">
          <input
            type="checkbox"
            className="mt-1 h-4 w-4"
            checked={desk.enabled}
            disabled={project.is_archived || save.isPending}
            onChange={(e) => {
              setSaved(false);
              save.mutate({ enabled: e.target.checked });
            }}
          />
          <span className="flex flex-col">
            <span className="font-medium">Take requests through the help portal</span>
            <span className="text-sm text-muted-foreground">
              Turning this off hides the desk from the portal. Existing tickets stay here and requesters can still follow them.
            </span>
          </span>
        </label>
        {desk.enabled && activeTypes === 0 ? (
          <Alert variant="warning">The desk only shows in the portal once it has at least one active request type. Add one below.</Alert>
        ) : null}
        {desk.enabled ? (
          <p className="text-sm">
            Agents work tickets in the{" "}
            <Link href={`/p/${project.key}/queue`} className="font-medium underline">
              Queue
            </Link>
            .
          </p>
        ) : null}
        <form
          className="flex flex-col gap-2"
          onSubmit={(e) => {
            e.preventDefault();
            setSaved(false);
            save.mutate({ portal_intro: intro });
          }}
        >
          <MarkdownEditor
            label="Introduction shown in the portal"
            value={intro}
            onChange={setIntro}
            rows={4}
            disabled={project.is_archived}
            placeholder="For example: We look after laptops, phones, accounts and access. Urgent? Call extension 100."
          />
          <span className="text-sm text-muted-foreground">Introduction shown in the portal (up to 5000 characters).</span>
          {errors.portal_intro ? <p className="text-sm text-danger">{errors.portal_intro}</p> : null}
          {save.error && !errors.portal_intro ? <Alert variant="destructive">{errorText(save.error)}</Alert> : null}
          {saved ? <Alert variant="success">Saved.</Alert> : null}
          <div>
            <Button type="submit" disabled={project.is_archived || save.isPending || intro === desk.portal_intro}>
              Save introduction
            </Button>
          </div>
        </form>
      </CardContent>
    </Card>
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
  const [saved, setSaved] = useState(false);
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
      setSaved(true);
    },
  });
  const errors = fieldErrors(save.error);
  const fieldProblem = errors.levels ?? errors.first_response_hours ?? errors.resolution_hours ?? errors.level;
  const changed = JSON.stringify(form) !== JSON.stringify(initial);
  const set = (level: SupportLevel, field: "first_response_hours" | "resolution_hours", value: string) => {
    setSaved(false);
    setForm({ ...form, [level]: { ...form[level], [field]: value } });
  };

  return (
    <Card>
      <CardHeader>
        <CardTitle>Support levels</CardTitle>
        <p className="text-sm text-muted-foreground">
          Every ticket has a level: L1, L2 or L3. Hours set here are the SLA targets for tickets at that level, in calendar
          hours from when the ticket was raised. Leave a box empty to use the request type&apos;s hours instead.
        </p>
      </CardHeader>
      <CardContent>
        <form
          className="flex flex-col gap-3"
          onSubmit={(e) => {
            e.preventDefault();
            save.mutate();
          }}
        >
          <div className="relative overflow-x-auto">
            <table className="w-full max-w-xl text-left text-sm">
              <caption className="sr-only">SLA targets per support level, in hours</caption>
              <thead className="text-muted-foreground">
                <tr className="border-b">
                  <th scope="col" className="py-2 pr-3 font-medium">Level</th>
                  <th scope="col" className="py-2 pr-3 font-medium">First response within (hours)</th>
                  <th scope="col" className="py-2 font-medium">Resolve within (hours)</th>
                </tr>
              </thead>
              <tbody>
                {SUPPORT_LEVELS.map((level) => (
                  <tr key={level} className="border-b last:border-0">
                    <th scope="row" className="py-2 pr-3 font-medium">
                      {level}
                    </th>
                    <td className="py-2 pr-3">
                      <Input
                        type="number"
                        min={1}
                        max={8760}
                        step={1}
                        className="w-32"
                        aria-label={`${level} first response within (hours)`}
                        placeholder="No target"
                        disabled={project.is_archived}
                        value={form[level].first_response_hours}
                        onChange={(e) => set(level, "first_response_hours", e.target.value)}
                      />
                    </td>
                    <td className="py-2">
                      <Input
                        type="number"
                        min={1}
                        max={8760}
                        step={1}
                        className="w-32"
                        aria-label={`${level} resolve within (hours)`}
                        placeholder="No target"
                        disabled={project.is_archived}
                        value={form[level].resolution_hours}
                        onChange={(e) => set(level, "resolution_hours", e.target.value)}
                      />
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
          <p className="text-sm text-muted-foreground">
            Changing these hours applies to tickets raised from now on, and to tickets whose level an agent changes.
          </p>
          {fieldProblem ? <Alert variant="destructive">{fieldProblem}</Alert> : save.error ? <Alert variant="destructive">{errorText(save.error)}</Alert> : null}
          {saved ? <Alert variant="success">Saved.</Alert> : null}
          <div>
            <Button type="submit" disabled={project.is_archived || save.isPending || !changed}>
              Save levels
            </Button>
          </div>
        </form>
      </CardContent>
    </Card>
  );
}

/** Senior people told when a ticket misses a target (docs/support-operations.md 4). */
function EscalationCard({ desk }: { desk: ServiceDesk }) {
  const { project } = useProject();
  const queryClient = useQueryClient();
  const members = useMembers(project.key);
  const current = desk.escalation_contacts ?? [];
  const [chosen, setChosen] = useState<Set<string>>(() => new Set(current.map((u) => u.id)));
  const [saved, setSaved] = useState(false);
  const save = useMutation({
    mutationFn: () =>
      apiPatch<ServiceDesk>(`/projects/${encodeURIComponent(project.key)}/service-desk`, { escalation_user_ids: [...chosen] }),
    onSuccess: (next) => {
      queryClient.setQueryData(serviceDeskKey(project.key), next);
      setChosen(new Set((next.escalation_contacts ?? []).map((u) => u.id)));
      setSaved(true);
    },
  });
  const errors = fieldErrors(save.error);
  const staff = (members.data ?? []).filter((m) => m.user.is_active).map((m) => ({ id: m.user.id, display_name: m.user.display_name }));
  // Contacts who are not (or no longer) members, such as global admins, stay listed so they can be removed.
  const others = current.filter((u) => !staff.some((m) => m.id === u.id));
  const people = [...staff, ...others.map((u) => ({ id: u.id, display_name: `${u.display_name} (not a member)` }))];
  const changed = chosen.size !== current.length || current.some((u) => !chosen.has(u.id));

  return (
    <Card>
      <CardHeader>
        <CardTitle>Escalation contacts</CardTitle>
        <p className="text-sm text-muted-foreground">
          Senior people told when a ticket misses its first response or resolution target, as well as the assignee (or the
          project admins when nobody is assigned). Choose from this project&apos;s members.
        </p>
      </CardHeader>
      <CardContent>
        <form
          className="flex flex-col gap-3"
          onSubmit={(e) => {
            e.preventDefault();
            save.mutate();
          }}
        >
          {members.isPending ? (
            <Loading />
          ) : members.error ? (
            <ErrorState error={members.error} />
          ) : (
            <fieldset className="flex flex-col gap-1">
              <legend className="sr-only">Escalation contacts</legend>
              {people.length === 0 ? <p className="text-sm text-muted-foreground">This project has no active members.</p> : null}
              <div className="grid gap-1 sm:grid-cols-2">
                {people.map((person) => (
                  <label key={person.id} className="flex items-center gap-2 rounded px-2 py-1.5 text-sm hover:bg-accent">
                    <input
                      type="checkbox"
                      className="h-4 w-4"
                      disabled={project.is_archived}
                      checked={chosen.has(person.id)}
                      onChange={(e) => {
                        setSaved(false);
                        const next = new Set(chosen);
                        if (e.target.checked) next.add(person.id);
                        else next.delete(person.id);
                        setChosen(next);
                      }}
                    />
                    {person.display_name}
                  </label>
                ))}
              </div>
            </fieldset>
          )}
          {errors.escalation_user_ids ? (
            <Alert variant="destructive">{errors.escalation_user_ids}</Alert>
          ) : save.error ? (
            <Alert variant="destructive">{errorText(save.error)}</Alert>
          ) : null}
          {saved ? <Alert variant="success">Saved.</Alert> : null}
          <div>
            <Button type="submit" disabled={project.is_archived || save.isPending || !changed}>
              Save contacts
            </Button>
          </div>
        </form>
      </CardContent>
    </Card>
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
  const [editing, setEditing] = useState<RequestType | "new" | null>(null);
  const deactivate = useMutation({
    mutationFn: (type: RequestType) => apiDelete(`/projects/${encodeURIComponent(project.key)}/request-types/${encodeURIComponent(type.id)}`),
    onSuccess: refresh,
  });
  const reactivate = useMutation({
    mutationFn: (type: RequestType) => apiPatch(`/projects/${encodeURIComponent(project.key)}/request-types/${encodeURIComponent(type.id)}`, { is_active: true }),
    onSuccess: refresh,
  });
  const busy = project.is_archived || deactivate.isPending || reactivate.isPending;
  const types = [...desk.request_types].sort((a, b) => Number(b.is_active) - Number(a.is_active) || a.position - b.position);

  return (
    <Card>
      <CardHeader>
        <div className="flex flex-wrap items-start justify-between gap-2">
          <div className="flex flex-col gap-1.5">
            <CardTitle>Request types</CardTitle>
            <p className="text-sm text-muted-foreground">
              The kinds of request people choose from. Each sets a priority, who gets the ticket and optional SLA targets in
              calendar hours.
            </p>
          </div>
          <Button disabled={project.is_archived} onClick={() => setEditing("new")}>
            Add request type
          </Button>
        </div>
      </CardHeader>
      <CardContent className="flex flex-col gap-3">
        {deactivate.error || reactivate.error ? <Alert variant="destructive">{errorText(deactivate.error ?? reactivate.error)}</Alert> : null}
        {types.length === 0 ? (
          <p className="text-sm text-muted-foreground">No request types yet. Add one, for example “Laptop problem” or “Access request”.</p>
        ) : (
          <div className="relative overflow-x-auto">
            <table className="w-full text-left text-sm">
              <thead className="text-muted-foreground">
                <tr className="border-b">
                  <th scope="col" className="py-2 pr-3 font-medium">Name</th>
                  <th scope="col" className="py-2 pr-3 font-medium">SLA</th>
                  <th scope="col" className="py-2 pr-3 font-medium">Level</th>
                  <th scope="col" className="py-2 pr-3 font-medium">Priority</th>
                  <th scope="col" className="py-2 pr-3 font-medium">Goes to</th>
                  <th scope="col" className="py-2 pr-3 font-medium">Open</th>
                  <th scope="col" className="py-2 font-medium">
                    <span className="sr-only">Actions</span>
                  </th>
                </tr>
              </thead>
              <tbody>
                {types.map((type) => (
                  <tr key={type.id} className="border-b align-top last:border-0">
                    <td className="py-2 pr-3">
                      <div className="font-medium">
                        {type.name} {type.is_active ? null : <Badge>Inactive</Badge>}
                      </div>
                      {type.description ? <div className="text-muted-foreground">{type.description}</div> : null}
                    </td>
                    <td className="py-2 pr-3">{slaSummary(type)}</td>
                    <td className="py-2 pr-3">{type.default_level ?? "L1"}</td>
                    <td className="py-2 pr-3 whitespace-nowrap">{PRIORITY_LABEL[type.default_priority]}</td>
                    <td className="py-2 pr-3">{type.default_assignee?.display_name ?? <span className="text-muted-foreground">Unassigned</span>}</td>
                    <td className="py-2 pr-3 tabular-nums">{type.open_tickets}</td>
                    <td className="py-2">
                      <div className="flex justify-end gap-1">
                        <Button size="sm" variant="outline" disabled={busy} onClick={() => setEditing(type)}>
                          Edit
                        </Button>
                        {type.is_active ? (
                          <Button size="sm" variant="ghost" disabled={busy} onClick={() => deactivate.mutate(type)}>
                            Deactivate
                          </Button>
                        ) : (
                          <Button size="sm" variant="ghost" disabled={busy} onClick={() => reactivate.mutate(type)}>
                            Reactivate
                          </Button>
                        )}
                      </div>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </CardContent>
      <RequestTypeDialog
        key={editing === null ? "closed" : editing === "new" ? "new" : editing.id}
        type={editing}
        onClose={() => setEditing(null)}
        onSaved={() => {
          setEditing(null);
          refresh();
        }}
      />
    </Card>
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
    onSuccess: onSaved,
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
      title={existing ? `Edit ${existing.name}` : "Add a request type"}
      className="w-[min(40rem,calc(100vw-2rem))]"
    >
      <form
        className="grid gap-3 sm:grid-cols-2"
        onSubmit={(e) => {
          e.preventDefault();
          save.mutate();
        }}
      >
        <Field label="Name" className="sm:col-span-2" error={errors.name}>
          {(props) => <Input {...props} value={form.name} maxLength={80} required autoFocus onChange={(e) => setForm({ ...form, name: e.target.value })} />}
        </Field>
        <Field label="Short description" hint="Shown under the name in the portal." className="sm:col-span-2" error={errors.description}>
          {(props) => <Input {...props} value={form.description} maxLength={500} onChange={(e) => setForm({ ...form, description: e.target.value })} />}
        </Field>
        <Field
          label="Guidance on the form"
          hint="Markdown shown above the details box, for example what to include."
          className="sm:col-span-2"
          error={errors.form_hint}
        >
          {(props) => <Textarea {...props} value={form.form_hint} maxLength={2000} rows={3} onChange={(e) => setForm({ ...form, form_hint: e.target.value })} />}
        </Field>
        <Field label="First response within (hours)" hint="Leave empty for no target." error={errors.first_response_hours}>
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
        <Field label="Resolve within (hours)" hint="Leave empty for no target." error={errors.resolution_hours}>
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
        <Field label="Priority" error={errors.default_priority}>
          {(props) => <PrioritySelect {...props} value={form.default_priority} onChange={(default_priority) => setForm({ ...form, default_priority })} />}
        </Field>
        <Field label="Level" hint="New tickets of this type start at this level." error={errors.default_level}>
          {(props) => (
            <NativeSelect {...props} value={form.default_level} onChange={(e) => setForm({ ...form, default_level: e.target.value as SupportLevel })}>
              {SUPPORT_LEVELS.map((level) => (
                <option key={level} value={level}>
                  {level}
                </option>
              ))}
            </NativeSelect>
          )}
        </Field>
        <Field label="Assign new tickets to" error={errors.default_assignee_id}>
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
        {otherError ? <Alert variant="destructive" className="sm:col-span-2">{errorText(save.error)}</Alert> : null}
        <div className="flex justify-end gap-2 sm:col-span-2">
          <Button variant="ghost" onClick={onClose}>
            Cancel
          </Button>
          <Button type="submit" disabled={save.isPending || !form.name.trim()}>
            {save.isPending ? "Saving…" : existing ? "Save" : "Add request type"}
          </Button>
        </div>
      </form>
    </Modal>
  );
}
