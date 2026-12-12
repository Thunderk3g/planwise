"use client";

import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import Link from "next/link";
import { useSearchParams } from "next/navigation";
import { useState, type ReactNode } from "react";

import { ErrorState, Loading } from "@/components/page";
import { projectQueryKey, useProject } from "@/components/project/context";
import { AddTeamCard, FieldsSettings, ModulesSettings, PlanSettings, RulesSettings } from "@/components/project/planning-settings";
import { LabelsSettings, StatusesSettings } from "@/components/project/workflow-settings";
import { clientOptions, useClients } from "@/components/tickets/client-data";
import { ServiceDeskSettings } from "@/components/tickets/service-desk-settings";
import { Alert } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import { ChoiceSelect } from "@/components/commit-inputs";
import { Field, Input, Select, Textarea } from "@/components/ui/input";
import { apiDelete, apiGet, apiPatch, apiPost, apiPut, errorText, fieldErrors } from "@/lib/api";
import { confirmThen } from "@/lib/confirm";
import type { DirectoryUser, Member, Project, Role } from "@/lib/types";
import { cn } from "@/lib/utils";

type SettingsTab = { id: string; label: string; render: () => ReactNode };

export default function ProjectSettingsPage() {
  const { project, isAdmin } = useProject();
  const params = useSearchParams();
  const tabs: SettingsTab[] = [
    { id: "general", label: "General", render: () => <GeneralSettings /> },
    { id: "members", label: "Members", render: () => <MembersSettings /> },
    { id: "statuses", label: "Statuses", render: () => <StatusesSettings /> },
    { id: "labels", label: "Labels", render: () => <LabelsSettings /> },
    { id: "tabs", label: "Tabs", render: () => <ModulesSettings /> },
    { id: "fields", label: "Custom fields", render: () => <FieldsSettings /> },
    { id: "rules", label: "Rules", render: () => <RulesSettings /> },
    { id: "service-desk", label: "Service desk", render: () => <ServiceDeskSettings /> },
  ];
  const current = tabs.find((t) => t.id === params.get("tab")) ?? tabs[0];

  if (!isAdmin) {
    return <Alert tone="info">Only project admins can change this project&apos;s settings.</Alert>;
  }
  return (
    <div className="flex flex-col gap-4 md:flex-row">
      <nav aria-label="Settings" className="flex flex-wrap gap-1 md:w-48 md:flex-col md:flex-nowrap">
        {tabs.map((tab) => (
          <Link
            key={tab.id}
            href={`/p/${project.key}/settings?tab=${tab.id}`}
            aria-current={tab.id === current.id ? "page" : undefined}
            className={cn(
              "rounded-md px-3 py-2 text-sm hover:bg-accent",
              tab.id === current.id && "bg-accent font-medium",
            )}
          >
            {tab.label}
          </Link>
        ))}
      </nav>
      <div className="min-w-0 flex-1">{current.render()}</div>
    </div>
  );
}

function GeneralSettings() {
  const { project } = useProject();
  const queryClient = useQueryClient();
  const [name, setName] = useState(project.name);
  const [description, setDescription] = useState(project.description);
  const [doneWindow, setDoneWindow] = useState(String(project.done_window_days));
  const [saved, setSaved] = useState(false);

  const save = useMutation({
    mutationFn: (changes: Partial<Project>) => apiPatch<Project>(`/projects/${project.key}`, changes),
    onSuccess: (updated) => {
      queryClient.setQueryData(projectQueryKey(project.key), updated);
      void queryClient.invalidateQueries({ queryKey: ["projects"] });
      setSaved(true);
    },
  });
  const archive = useMutation({
    mutationFn: (archived: boolean) =>
      apiPost<Project>(`/projects/${project.key}/${archived ? "archive" : "unarchive"}`),
    onSuccess: (updated) => {
      queryClient.setQueryData(projectQueryKey(project.key), updated);
      void queryClient.invalidateQueries({ queryKey: ["projects"] });
    },
  });
  const errors = fieldErrors(save.error);

  return (
    <div className="flex flex-col gap-4">
      <Card>
        <CardHeader>
          <CardTitle>General</CardTitle>
        </CardHeader>
        <CardContent>
          <form
            className="flex max-w-xl flex-col gap-4"
            onSubmit={(e) => {
              e.preventDefault();
              setSaved(false);
              save.mutate({ name, description, done_window_days: Number(doneWindow) });
            }}
          >
            {save.error && !Object.keys(errors).length ? <Alert tone="danger">{errorText(save.error)}</Alert> : null}
            {saved ? <Alert tone="success">Saved.</Alert> : null}
            <Field label="Name" error={errors.name}>
              {(props) => (
                <Input {...props} value={name} onChange={(e) => setName(e.target.value)} disabled={project.is_archived} />
              )}
            </Field>
            <Field label="Description" error={errors.description}>
              {(props) => (
                <Textarea
                  {...props}
                  value={description}
                  onChange={(e) => setDescription(e.target.value)}
                  disabled={project.is_archived}
                />
              )}
            </Field>
            <Field
              label="Days the board shows finished items"
              hint="Items in a Done status stay on the board for this many days."
              error={errors.done_window_days}
            >
              {(props) => (
                <Input
                  {...props}
                  type="number"
                  min={1}
                  max={365}
                  value={doneWindow}
                  onChange={(e) => setDoneWindow(e.target.value)}
                  disabled={project.is_archived}
                  className="w-32"
                />
              )}
            </Field>
            <div>
              <Button type="submit" disabled={save.isPending || project.is_archived}>
                Save
              </Button>
            </div>
          </form>
        </CardContent>
      </Card>
      <ClientSettings />
      <PlanSettings />
      <Card>
        <CardHeader>
          <CardTitle>Optional features</CardTitle>
        </CardHeader>
        <CardContent className="flex flex-col gap-3">
          <Toggle
            label="Sprints"
            hint="Plan work in time-boxed sprints. Turning this off hides sprints but keeps their data."
            checked={project.sprints_enabled}
            disabled={project.is_archived || save.isPending}
            onChange={(value) => save.mutate({ sprints_enabled: value })}
          />
          <Toggle
            label="Story points"
            hint="Let people estimate items with points."
            checked={project.story_points_enabled}
            disabled={project.is_archived || save.isPending}
            onChange={(value) => save.mutate({ story_points_enabled: value })}
          />
        </CardContent>
      </Card>
      <Card>
        <CardHeader>
          <CardTitle>Export</CardTitle>
        </CardHeader>
        <CardContent className="flex flex-col items-start gap-2">
          <p className="text-sm text-muted-foreground">Every item in this project as a CSV file (opens in Excel; Nepali text included).</p>
          <a className="inline-flex h-9 items-center rounded-md bg-muted px-3.5 text-sm font-medium hover:bg-border" href={`/api/v1/projects/${project.key}/export.csv`} download>
            Download CSV
          </a>
        </CardContent>
      </Card>
      <Card>
        <CardHeader>
          <CardTitle>{project.is_archived ? "Unarchive" : "Archive"}</CardTitle>
        </CardHeader>
        <CardContent className="flex flex-col items-start gap-3">
          <p className="text-sm text-muted-foreground">
            {project.is_archived
              ? "Unarchiving lets members change items again."
              : "Archiving keeps everything readable but stops all changes. You can unarchive it later."}
          </p>
          {archive.error ? <Alert tone="danger">{errorText(archive.error)}</Alert> : null}
          <Button
            variant={project.is_archived ? "default" : "outline"}
            disabled={archive.isPending}
            onClick={() => (project.is_archived ? archive.mutate(false) : confirmThen(`Archive ${project.name}? Nobody can change anything in it until it is unarchived.`, () => archive.mutate(true)))}
          >
            {project.is_archived ? "Unarchive project" : "Archive project"}
          </Button>
        </CardContent>
      </Card>
    </div>
  );
}

/** The company this project is for (docs/support-operations.md 1). */
function ClientSettings() {
  const { project } = useProject();
  const queryClient = useQueryClient();
  const clients = useClients();
  const save = useMutation({
    mutationFn: (clientId: string | null) => apiPatch<Project>(`/projects/${project.key}`, { client_id: clientId }),
    onSuccess: (updated) => {
      queryClient.setQueryData(projectQueryKey(project.key), updated);
      void queryClient.invalidateQueries({ queryKey: ["projects"] });
    },
  });
  const errors = fieldErrors(save.error);
  return (
    <Card>
      <CardHeader>
        <CardTitle>Client</CardTitle>
        <p className="text-sm text-muted-foreground">
          The company this project&apos;s work is for. Time logged here counts against it in the time report, and on a
          service desk it is the client for tickets from people who have no client of their own.
        </p>
      </CardHeader>
      <CardContent className="flex max-w-xl flex-col gap-3">
        <Field label="Client" error={errors.client_id}>
          {(props) => (
            <Select
              {...props}
              value={project.client?.id ?? ""}
              disabled={project.is_archived || save.isPending || clients.isPending}
              onChange={(e) => save.mutate(e.target.value || null)}
            >
              <option value="">No client</option>
              {clientOptions(clients.data, project.client).map((c) => (
                <option key={c.id} value={c.id}>
                  {c.name}
                </option>
              ))}
            </Select>
          )}
        </Field>
        {clients.error ? <Alert tone="danger">{errorText(clients.error)}</Alert> : null}
        {save.error && !errors.client_id ? <Alert tone="danger">{errorText(save.error)}</Alert> : null}
        {save.isSuccess ? <Alert tone="success">Saved.</Alert> : null}
      </CardContent>
    </Card>
  );
}

function Toggle({
  label,
  hint,
  checked,
  disabled,
  onChange,
}: {
  label: string;
  hint: string;
  checked: boolean;
  disabled?: boolean;
  onChange: (value: boolean) => void;
}) {
  return (
    <label className="flex items-start gap-3">
      <input
        type="checkbox"
        className="mt-1 h-4 w-4"
        checked={checked}
        disabled={disabled}
        onChange={(e) => onChange(e.target.checked)}
      />
      <span className="flex flex-col">
        <span className="font-medium">{label}</span>
        <span className="text-sm text-muted-foreground">{hint}</span>
      </span>
    </label>
  );
}

const ROLE_OPTIONS: { value: Role; label: string; hint: string }[] = [
  { value: "viewer", label: "View only", hint: "Can read everything, can't change anything" },
  { value: "member", label: "Member", hint: "Creates and updates items, comments, uploads" },
  { value: "admin", label: "Project admin", hint: "Also manages members, statuses, labels and sprints" },
];

function MembersSettings() {
  const { project } = useProject();
  const queryClient = useQueryClient();
  const membersKey = ["project", project.key, "members"];
  const members = useQuery({
    queryKey: membersKey,
    queryFn: () => apiGet<Member[]>(`/projects/${project.key}/members`),
  });
  const [search, setSearch] = useState("");
  const [newRole, setNewRole] = useState<Role>("member");
  const directory = useQuery({
    queryKey: ["users", search],
    queryFn: () => apiGet<DirectoryUser[]>(`/users?q=${encodeURIComponent(search)}`),
    enabled: search.trim().length >= 2,
  });
  const setRole = useMutation({
    mutationFn: ({ userId, role }: { userId: string; role: Role }) =>
      apiPut(`/projects/${project.key}/members/${userId}`, { role }),
    onSuccess: () => {
      setSearch("");
      void queryClient.invalidateQueries({ queryKey: membersKey });
    },
  });
  const remove = useMutation({
    mutationFn: (userId: string) => apiDelete(`/projects/${project.key}/members/${userId}`),
    onSuccess: () => void queryClient.invalidateQueries({ queryKey: membersKey }),
  });
  const memberIds = new Set(members.data?.map((m) => m.user.id));
  const candidates = (directory.data ?? []).filter((u) => !memberIds.has(u.id));
  const busy = project.is_archived || setRole.isPending || remove.isPending;

  return (
    <div className="flex flex-col gap-4">
      <Card>
        <CardHeader>
          <CardTitle>Add people</CardTitle>
          <p className="text-sm text-muted-foreground">
            People need a Planwise account first. A Planwise admin can invite new people.
          </p>
        </CardHeader>
        <CardContent className="flex flex-col gap-3">
          <div className="flex flex-col gap-3 sm:flex-row">
            <Field label="Find a person" className="flex-1">
              {(props) => (
                <Input
                  {...props}
                  placeholder="Type a name or email"
                  value={search}
                  onChange={(e) => setSearch(e.target.value)}
                  disabled={project.is_archived}
                />
              )}
            </Field>
            <Field label="Role">
              {(props) => (
                <Select {...props} value={newRole} onChange={(e) => setNewRole(e.target.value as Role)}>
                  {ROLE_OPTIONS.map((o) => (
                    <option key={o.value} value={o.value}>
                      {o.label}
                    </option>
                  ))}
                </Select>
              )}
            </Field>
          </div>
          {search.trim().length >= 2 ? (
            candidates.length ? (
              <ul className="flex flex-col divide-y rounded-md border">
                {candidates.map((user) => (
                  <li key={user.id} className="flex items-center justify-between gap-2 px-3 py-2">
                    <span className="text-sm">
                      {user.display_name} <span className="text-muted-foreground">{user.email}</span>
                    </span>
                    <Button size="sm" disabled={busy} onClick={() => setRole.mutate({ userId: user.id, role: newRole })}>
                      Add
                    </Button>
                  </li>
                ))}
              </ul>
            ) : directory.isFetching ? null : (
              <p className="text-sm text-muted-foreground">No one else matches.</p>
            )
          ) : null}
          {setRole.error ? <Alert tone="danger">{errorText(setRole.error)}</Alert> : null}
        </CardContent>
      </Card>
      <AddTeamCard roles={ROLE_OPTIONS} />
      <Card>
        <CardHeader>
          <CardTitle>Members</CardTitle>
          <p className="text-sm text-muted-foreground">
            {ROLE_OPTIONS.map((o) => `${o.label}: ${o.hint.toLowerCase()}`).join(". ")}.
          </p>
        </CardHeader>
        <CardContent>
          {members.isPending ? (
            <Loading />
          ) : members.error ? (
            <ErrorState error={members.error} />
          ) : (
            <ul className="flex flex-col divide-y">
              {members.data.map((m) => (
                <li key={m.user.id} className="flex flex-wrap items-center justify-between gap-2 py-2">
                  <span className="flex flex-col">
                    <span className="font-medium">
                      {m.user.display_name}
                      {!m.user.is_active ? <span className="text-muted-foreground"> (deactivated)</span> : null}
                    </span>
                    <span className="text-sm text-muted-foreground">{m.user.email}</span>
                  </span>
                  <span className="flex items-center gap-2">
                    <ChoiceSelect
                      aria-label={`Role for ${m.user.display_name}`}
                      value={m.role}
                      disabled={busy}
                      onChoose={(role) => setRole.mutate({ userId: m.user.id, role: role as Role })}
                      className="w-40"
                    >
                      {ROLE_OPTIONS.map((o) => (
                        <option key={o.value} value={o.value}>
                          {o.label}
                        </option>
                      ))}
                    </ChoiceSelect>
                    <Button variant="ghost" size="sm" disabled={busy} onClick={() => confirmThen(`Remove ${m.user.display_name} from ${project.name}?`, () => remove.mutate(m.user.id))}>
                      Remove
                    </Button>
                  </span>
                </li>
              ))}
            </ul>
          )}
          {remove.error ? <Alert tone="danger">{errorText(remove.error)}</Alert> : null}
        </CardContent>
      </Card>
    </div>
  );
}
