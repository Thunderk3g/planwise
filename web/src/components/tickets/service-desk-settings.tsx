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
import { Dialog } from "@/components/ui/dialog";
import { Field, Input, Select, Textarea } from "@/components/ui/input";
import { apiDelete, apiPatch, apiPost, errorText, fieldErrors } from "@/lib/api";
import { PRIORITY_LABEL } from "@/lib/issues";
import type { RequestType, ServiceDesk } from "@/lib/types";

/** Project settings: turn the project into a help desk and set up its request types. */
export function ServiceDeskSettings() {
  const { project } = useProject();
  const desk = useServiceDesk(project.key);
  if (desk.isPending) return <Loading />;
  if (desk.error) return <ErrorState error={desk.error} />;
  return (
    <div className="flex flex-col gap-4">
      <DeskCard desk={desk.data} />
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
          Everyone with a TaskHub sign-in can raise a request with this team in the help portal. Each request becomes an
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
          <Alert tone="warn">The desk only shows in the portal once it has at least one active request type. Add one below.</Alert>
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
          {save.error && !errors.portal_intro ? <Alert tone="danger">{errorText(save.error)}</Alert> : null}
          {saved ? <Alert tone="success">Saved.</Alert> : null}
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
        {deactivate.error || reactivate.error ? <Alert tone="danger">{errorText(deactivate.error ?? reactivate.error)}</Alert> : null}
        {types.length === 0 ? (
          <p className="text-sm text-muted-foreground">No request types yet. Add one, for example “Laptop problem” or “Access request”.</p>
        ) : (
          <div className="overflow-x-auto">
            <table className="w-full text-left text-sm">
              <thead className="text-muted-foreground">
                <tr className="border-b">
                  <th scope="col" className="py-2 pr-3 font-medium">Name</th>
                  <th scope="col" className="py-2 pr-3 font-medium">SLA</th>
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
                    <td className="py-2 pr-3 whitespace-nowrap">{PRIORITY_LABEL[type.default_priority]}</td>
                    <td className="py-2 pr-3">{type.default_assignee?.display_name ?? <span className="text-muted-foreground">Unassigned</span>}</td>
                    <td className="py-2 pr-3 tabular-nums">{type.open_tickets}</td>
                    <td className="py-2">
                      <div className="flex flex-wrap justify-end gap-1">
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
      };
      return existing
        ? apiPatch<RequestType>(`/projects/${encodeURIComponent(project.key)}/request-types/${encodeURIComponent(existing.id)}`, body)
        : apiPost<RequestType>(`/projects/${encodeURIComponent(project.key)}/request-types`, body);
    },
    onSuccess: onSaved,
  });
  const errors = fieldErrors(save.error);
  const shown = new Set(["name", "description", "form_hint", "default_priority", "first_response_hours", "resolution_hours", "default_assignee_id"]);
  const otherError = save.error && !Object.keys(errors).some((field) => shown.has(field));
  // Only people who can edit can take tickets (docs/ticketing.md).
  const agents = (members.data ?? []).filter((m) => m.user.is_active && (m.role === "member" || m.role === "admin"));
  const currentMissing = existing?.default_assignee && !agents.some((m) => m.user.id === existing.default_assignee!.id);

  return (
    <Dialog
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
        <Field label="Assign new tickets to" error={errors.default_assignee_id}>
          {(props) => (
            <Select {...props} value={form.default_assignee_id} onChange={(e) => setForm({ ...form, default_assignee_id: e.target.value })}>
              <option value="">Nobody (the queue)</option>
              {currentMissing && existing?.default_assignee ? (
                <option value={existing.default_assignee.id}>{existing.default_assignee.display_name} (can no longer take tickets)</option>
              ) : null}
              {agents.map((m) => (
                <option key={m.user.id} value={m.user.id}>
                  {m.user.display_name}
                </option>
              ))}
            </Select>
          )}
        </Field>
        {otherError ? <Alert tone="danger" className="sm:col-span-2">{errorText(save.error)}</Alert> : null}
        <div className="flex justify-end gap-2 sm:col-span-2">
          <Button variant="ghost" onClick={onClose}>
            Cancel
          </Button>
          <Button type="submit" disabled={save.isPending || !form.name.trim()}>
            {save.isPending ? "Saving…" : existing ? "Save" : "Add request type"}
          </Button>
        </div>
      </form>
    </Dialog>
  );
}
