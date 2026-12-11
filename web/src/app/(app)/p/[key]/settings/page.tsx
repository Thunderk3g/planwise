"use client";

import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { ArchiveIcon, ArchiveRestoreIcon, DownloadIcon, UserMinusIcon, UserPlusIcon } from "lucide-react";
import { useSearchParams } from "next/navigation";
import { useState, type ReactNode } from "react";

import { ChoiceSelect } from "@/components/commit-inputs";
import { useConfirm } from "@/components/confirm-dialog";
import { Field, SwitchField } from "@/components/form";
import { NavTabs } from "@/components/nav-tabs";
import { EmptyState, ErrorState } from "@/components/page";
import { projectQueryKey, useProject } from "@/components/project/context";
import { AddTeamCard, FieldsSettings, ModulesSettings, PlanSettings, RulesSettings } from "@/components/project/planning-settings";
import { RoleSelect, SettingsList, SettingsListSkeleton } from "@/components/project/settings-bits";
import { LabelsSettings, StatusesSettings } from "@/components/project/workflow-settings";
import { SettingsLayout, SettingsSection } from "@/components/settings";
import { clientOptions, useClients } from "@/components/tickets/client-data";
import { ServiceDeskSettings } from "@/components/tickets/service-desk-settings";
import { Alert } from "@/components/ui/alert";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Textarea } from "@/components/ui/textarea";
import { UserAvatar } from "@/components/user-avatar";
import { apiDelete, apiGet, apiPatch, apiPost, apiPut, errorText, fieldErrors } from "@/lib/api";
import { notify } from "@/lib/notify";
import type { DirectoryUser, Member, Project, Role } from "@/lib/types";

type SettingsTab = { id: string; label: string; render: () => ReactNode };

export default function ProjectSettingsPage() {
  const { project, isAdmin } = useProject();
  const params = useSearchParams();
  const tabs: SettingsTab[] = [
    { id: "general", label: "General", render: () => <GeneralSettings /> },
    { id: "members", label: "Members", render: () => <MembersSettings /> },
    { id: "statuses", label: "Statuses", render: () => <SettingsLayout><StatusesSettings /></SettingsLayout> },
    { id: "labels", label: "Labels", render: () => <SettingsLayout><LabelsSettings /></SettingsLayout> },
    { id: "tabs", label: "Tabs", render: () => <SettingsLayout><ModulesSettings /></SettingsLayout> },
    { id: "fields", label: "Custom fields", render: () => <SettingsLayout><FieldsSettings /></SettingsLayout> },
    { id: "rules", label: "Rules", render: () => <SettingsLayout><RulesSettings /></SettingsLayout> },
    { id: "service-desk", label: "Service desk", render: () => <ServiceDeskSettings /> },
  ];
  const current = tabs.find((t) => t.id === params.get("tab")) ?? tabs[0];

  if (!isAdmin) {
    return <Alert variant="info">Only project admins can change this project&apos;s settings.</Alert>;
  }
  return (
    <div className="flex min-w-0 flex-col gap-4">
      <NavTabs
        label="Settings"
        level={2}
        tabs={tabs.map((tab) => ({
          href: `/p/${project.key}/settings?tab=${tab.id}`,
          label: tab.label,
          current: tab.id === current.id,
        }))}
      />
      <div className="min-w-0">{current.render()}</div>
    </div>
  );
}

function GeneralSettings() {
  const { project } = useProject();
  const queryClient = useQueryClient();
  const confirm = useConfirm();
  const [name, setName] = useState(project.name);
  const [description, setDescription] = useState(project.description);
  const [doneWindow, setDoneWindow] = useState(String(project.done_window_days));

  const save = useMutation({
    mutationFn: (changes: Partial<Project>) => apiPatch<Project>(`/projects/${project.key}`, changes),
    onSuccess: (updated) => {
      queryClient.setQueryData(projectQueryKey(project.key), updated);
      void queryClient.invalidateQueries({ queryKey: ["projects"] });
      notify.success("Project settings saved.", { id: "project-settings" });
    },
  });
  const archive = useMutation({
    mutationFn: (archived: boolean) =>
      apiPost<Project>(`/projects/${project.key}/${archived ? "archive" : "unarchive"}`),
    onSuccess: (updated) => {
      queryClient.setQueryData(projectQueryKey(project.key), updated);
      void queryClient.invalidateQueries({ queryKey: ["projects"] });
      notify.success(updated.is_archived ? "Project archived." : "Project unarchived.");
    },
  });
  const errors = fieldErrors(save.error);
  // One request saves both the form and the switches; show a failure next to what was changed.
  const fromSwitch = !!save.variables && ("sprints_enabled" in save.variables || "story_points_enabled" in save.variables);

  return (
    <SettingsLayout>
      <SettingsSection
        title="General"
        description="The project's name and description, as people see them in the list of projects."
        onSubmit={() => save.mutate({ name, description, done_window_days: Number(doneWindow) })}
        footer={
          <Button type="submit" disabled={save.isPending || project.is_archived}>
            {save.isPending && !fromSwitch ? "Saving…" : "Save"}
          </Button>
        }
      >
        <Field label="Name" error={errors.name}>
          {(props) => (
            <Input {...props} value={name} onChange={(e) => setName(e.target.value)} disabled={project.is_archived} />
          )}
        </Field>
        <Field label="Description" hint="A sentence or two about what this project is for." error={errors.description}>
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
        {save.error && !fromSwitch && !Object.keys(errors).length ? <Alert variant="destructive">{errorText(save.error)}</Alert> : null}
      </SettingsSection>
      <ClientSettings />
      <PlanSettings />
      <SettingsSection title="Optional features" description="Switch on what this team uses. Each one takes effect at once.">
        <SwitchField
          label="Sprints"
          hint="Plan work in time-boxed sprints. Turning this off hides sprints but keeps their data."
          checked={project.sprints_enabled}
          disabled={project.is_archived || save.isPending}
          onCheckedChange={(value) => save.mutate({ sprints_enabled: value })}
        />
        <SwitchField
          label="Story points"
          hint="Let people estimate items with points."
          checked={project.story_points_enabled}
          disabled={project.is_archived || save.isPending}
          onCheckedChange={(value) => save.mutate({ story_points_enabled: value })}
        />
        {save.error && fromSwitch ? <Alert variant="destructive">{errorText(save.error)}</Alert> : null}
      </SettingsSection>
      <SettingsSection
        title="Export"
        description="Every item in this project as a CSV file. It opens in Excel, and Nepali text is kept."
      >
        <div>
          <Button asChild variant="outline">
            <a href={`/api/v1/projects/${project.key}/export.csv`} download>
              <DownloadIcon aria-hidden />
              Download CSV
            </a>
          </Button>
        </div>
      </SettingsSection>
      <SettingsSection
        title={project.is_archived ? "Unarchive this project" : "Archive this project"}
        description={
          project.is_archived
            ? "Unarchiving lets members change items again."
            : "Archiving keeps everything readable but stops all changes. You can unarchive it later."
        }
        danger={!project.is_archived}
      >
        {archive.error ? <Alert variant="destructive">{errorText(archive.error)}</Alert> : null}
        <div>
          {project.is_archived ? (
            <Button disabled={archive.isPending} onClick={() => archive.mutate(!project.is_archived)}>
              <ArchiveRestoreIcon aria-hidden />
              {archive.isPending ? "Unarchiving…" : "Unarchive project"}
            </Button>
          ) : (
            <Button
              variant="outline"
              className="text-destructive hover:text-destructive"
              disabled={archive.isPending}
              onClick={async () => {
                const ok = await confirm({
                  title: `Archive ${project.name}?`,
                  description:
                    "Everyone can still read the project, but no one can change anything in it until a project admin unarchives it here.",
                  confirmLabel: "Archive",
                  destructive: true,
                });
                if (ok) archive.mutate(!project.is_archived);
              }}
            >
              <ArchiveIcon aria-hidden />
              {archive.isPending ? "Archiving…" : "Archive project"}
            </Button>
          )}
        </div>
      </SettingsSection>
    </SettingsLayout>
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
      notify.success("Client saved.", { id: "project-client" });
    },
  });
  const errors = fieldErrors(save.error);
  return (
    <SettingsSection
      title="Client"
      description={
        <>
          The company this project&apos;s work is for. Time logged here counts against it in the time report, and on a
          service desk it is the client for tickets from people who have no client of their own.
        </>
      }
    >
      <Field label="Client" hint="Saved as soon as you choose." error={errors.client_id}>
        {(props) => (
          // One save for the client the person stops on, not one for each the arrow keys pass.
          <ChoiceSelect
            {...props}
            value={project.client?.id ?? ""}
            disabled={project.is_archived || save.isPending || clients.isPending}
            onChoose={(id) => save.mutate(id || null)}
            wrapperClassName="sm:max-w-sm"
          >
            <option value="">No client</option>
            {clientOptions(clients.data, project.client).map((c) => (
              <option key={c.id} value={c.id}>
                {c.name}
              </option>
            ))}
          </ChoiceSelect>
        )}
      </Field>
      {clients.error ? <ErrorState error={clients.error} onRetry={() => void clients.refetch()} /> : null}
      {save.error && !errors.client_id ? <Alert variant="destructive">{errorText(save.error)}</Alert> : null}
    </SettingsSection>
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
  const confirm = useConfirm();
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
  const roleLabel = (role: Role) => ROLE_OPTIONS.find((o) => o.value === role)?.label ?? role;

  return (
    <SettingsLayout>
      <SettingsSection
        title="Add people"
        description="People need a Planwise account first. A Planwise admin can invite new people."
      >
        <div className="grid gap-4 sm:grid-cols-[minmax(0,1fr)_12rem]">
          <Field label="Find a person" hint="Type at least two letters of a name or an email address.">
            {(props) => (
              <Input
                {...props}
                type="search"
                placeholder="Type a name or email"
                value={search}
                onChange={(e) => setSearch(e.target.value)}
                disabled={project.is_archived}
              />
            )}
          </Field>
          <Field label="Role">
            {(props) => <RoleSelect {...props} value={newRole} onValueChange={setNewRole} roles={ROLE_OPTIONS} />}
          </Field>
        </div>
        {search.trim().length >= 2 ? (
          candidates.length ? (
            <SettingsList aria-label="People you can add">
              {candidates.map((user) => (
                <li key={user.id} className="flex items-center gap-3 px-3 py-2">
                  <UserAvatar name={user.display_name} />
                  <span className="flex min-w-0 flex-1 flex-col text-sm">
                    <span className="truncate font-medium">{user.display_name}</span>
                    <span className="truncate text-muted-foreground">{user.email}</span>
                  </span>
                  <Button
                    size="sm"
                    variant="outline"
                    aria-label={`Add ${user.display_name}`}
                    disabled={busy}
                    onClick={() =>
                      setRole.mutate(
                        { userId: user.id, role: newRole },
                        { onSuccess: () => notify.success(`${user.display_name} added to the project.`) },
                      )
                    }
                  >
                    <UserPlusIcon aria-hidden />
                    Add
                  </Button>
                </li>
              ))}
            </SettingsList>
          ) : directory.error ? (
            <ErrorState error={directory.error} onRetry={() => void directory.refetch()} />
          ) : directory.isFetching ? null : (
            <p role="status" className="text-sm text-muted-foreground">
              No one else matches. Check the spelling, or ask a Planwise admin to invite them.
            </p>
          )
        ) : null}
        {setRole.error ? <Alert variant="destructive">{errorText(setRole.error)}</Alert> : null}
      </SettingsSection>
      <AddTeamCard roles={ROLE_OPTIONS} />
      <SettingsSection
        title="Members"
        description={
          <>
            Everyone who can open this project, and what each may do.
            <ul className="mt-1.5 flex list-disc flex-col gap-0.5 pl-5">
              {ROLE_OPTIONS.map((o) => (
                <li key={o.value}>
                  <span className="font-medium text-foreground">{o.label}:</span> {o.hint.toLowerCase()}.
                </li>
              ))}
            </ul>
          </>
        }
      >
        {members.isPending ? (
          <SettingsListSkeleton rows={4} label="Loading the members" />
        ) : members.error ? (
          <ErrorState error={members.error} onRetry={() => void members.refetch()} />
        ) : members.data.length === 0 ? (
          <EmptyState compact headingLevel="h3" title="No members yet">
            Find a person above and add them, or add a whole team.
          </EmptyState>
        ) : (
          <SettingsList aria-label="Members of this project">
            {members.data.map((m) => (
              <li key={m.user.id} className="flex flex-wrap items-center gap-x-3 gap-y-2 px-3 py-2.5">
                <span className="flex min-w-48 flex-1 items-center gap-3">
                  <UserAvatar name={m.user.display_name} />
                  <span className="flex min-w-0 flex-col text-sm">
                    <span className="flex flex-wrap items-center gap-x-2 font-medium">
                      {m.user.display_name}
                      {!m.user.is_active ? <Badge>Deactivated</Badge> : null}
                    </span>
                    <span className="truncate text-muted-foreground">{m.user.email}</span>
                  </span>
                </span>
                <span className="flex items-center gap-2">
                  <RoleSelect
                    aria-label={`Role for ${m.user.display_name}`}
                    value={m.role}
                    roles={ROLE_OPTIONS}
                    disabled={busy}
                    size="sm"
                    className="w-40"
                    onValueChange={(role) =>
                      setRole.mutate(
                        { userId: m.user.id, role },
                        { onSuccess: () => notify.success(`Role of ${m.user.display_name} changed to ${roleLabel(role)}.`) },
                      )
                    }
                  />
                  <Button
                    variant="ghost"
                    size="sm"
                    className="text-destructive hover:text-destructive"
                    aria-label={`Remove ${m.user.display_name}`}
                    disabled={busy}
                    onClick={async () => {
                      const ok = await confirm({
                        title: `Remove ${m.user.display_name} from ${project.name}?`,
                        description: "They will no longer be a member of this project. You can add them again at any time.",
                        confirmLabel: "Remove",
                        destructive: true,
                      });
                      if (ok) remove.mutate(m.user.id, { onSuccess: () => notify.success(`${m.user.display_name} removed.`) });
                    }}
                  >
                    <UserMinusIcon aria-hidden />
                    Remove
                  </Button>
                </span>
              </li>
            ))}
          </SettingsList>
        )}
        {remove.error ? <Alert variant="destructive">{errorText(remove.error)}</Alert> : null}
      </SettingsSection>
    </SettingsLayout>
  );
}
