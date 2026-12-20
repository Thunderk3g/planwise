"use client";

import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import {
  Building2Icon,
  KeyRoundIcon,
  LockOpenIcon,
  MicIcon,
  ShieldCheckIcon,
  ShieldOffIcon,
  UserCheckIcon,
  UserPlusIcon,
  UserXIcon,
  UsersIcon,
} from "lucide-react";
import { useState } from "react";

import { useConfirm } from "@/components/confirm-dialog";
import { CopyLink } from "@/components/copy-link";
import { DataTable, type RowAction } from "@/components/data-table";
import { CheckboxField, ChoiceCards, Field, FormActions } from "@/components/form";
import { Modal } from "@/components/modal";
import { EmptyState, ErrorState, PageIntro, Section, TableSkeleton } from "@/components/page";
import { useMe } from "@/components/session";
import { clientOptions, useClients } from "@/components/tickets/client-data";
import { Alert } from "@/components/ui/alert";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { NativeSelect } from "@/components/ui/native-select";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import { UserAvatar } from "@/components/user-avatar";
import { apiDelete, apiGet, apiPatch, apiPost, errorText, fieldErrors } from "@/lib/api";
import { formatDate, formatDateTime } from "@/lib/format";
import { notify } from "@/lib/notify";
import { clientChangeQuestion } from "@/lib/tickets";
import type { AccountType, AdminUser, Invite, Project, Role } from "@/lib/types";

type PeopleData = { users: AdminUser[]; invites: Invite[] };

export default function AdminPeoplePage() {
  const people = useQuery({ queryKey: ["admin", "users"], queryFn: () => apiGet<PeopleData>("/admin/users") });
  const [inviting, setInviting] = useState(false);
  return (
    <div className="flex min-w-0 flex-col gap-6">
      <PageIntro
        actions={
          <Button onClick={() => setInviting(true)}>
            <UserPlusIcon aria-hidden />
            Invite someone
          </Button>
        }
      >
        Everyone with an account on this server. Invite people, pass on a password reset link, and choose who is a
        Planwise admin.
      </PageIntro>
      {people.isPending ? (
        <TableSkeleton rows={6} columns={4} />
      ) : people.error ? (
        <ErrorState error={people.error} onRetry={() => void people.refetch()} />
      ) : (
        <>
          {people.data.invites.length ? <PendingInvites invites={people.data.invites} /> : null}
          <PeopleTable users={people.data.users} onInvite={() => setInviting(true)} />
        </>
      )}
      {inviting ? <InviteDialog onClose={() => setInviting(false)} /> : null}
    </div>
  );
}

const ROLES: { value: Role; label: string }[] = [
  { value: "viewer", label: "View only" },
  { value: "member", label: "Member" },
  { value: "admin", label: "Project admin" },
];

function InviteDialog({ onClose }: { onClose: () => void }) {
  const me = useMe();
  const queryClient = useQueryClient();
  const projects = useQuery({ queryKey: ["projects", { archived: false }], queryFn: () => apiGet<Project[]>("/projects") });
  const [email, setEmail] = useState("");
  const [projectKey, setProjectKey] = useState("");
  const [role, setRole] = useState<Role>("member");
  const [makeAdmin, setMakeAdmin] = useState(false);
  const [accountType, setAccountType] = useState<AccountType>("staff");
  const [clientId, setClientId] = useState("");
  const clients = useClients();
  const requester = accountType === "requester";
  const invite = useMutation({
    mutationFn: () =>
      apiPost<{ link: string; emailed: boolean; invite: Invite }>("/admin/invites", {
        email,
        account_type: accountType,
        // A portal-only account never joins a project or becomes an admin.
        make_admin: requester ? false : makeAdmin,
        project_key: requester ? null : projectKey || null,
        project_role: !requester && projectKey ? role : null,
        client_id: clientId || null,
      }),
    onSuccess: () => {
      setEmail("");
      void queryClient.invalidateQueries({ queryKey: ["admin", "users"] });
      void queryClient.invalidateQueries({ queryKey: ["me"] }); // places left
    },
  });
  const errors = fieldErrors(invite.error);

  // The invite exists: the dialog now shows its link, to copy and pass on.
  if (invite.data) {
    return (
      <Modal
        open
        onClose={onClose}
        title="Invite created"
        description={
          invite.data.emailed
            ? "They have 72 hours to accept. The link works once."
            : "Email isn't set up on this server, so send the link yourself, for example in chat. It works once, for 72 hours."
        }
      >
        <CopyLink
          link={invite.data.link}
          label={
            invite.data.emailed
              ? `Invite emailed to ${invite.data.invite.email}. The link is also here:`
              : `Send this link to ${invite.data.invite.email}:`
          }
        />
        <FormActions>
          <Button variant="ghost" onClick={() => invite.reset()}>
            Invite someone else
          </Button>
          <Button onClick={onClose}>Done</Button>
        </FormActions>
      </Modal>
    );
  }

  return (
    <Modal
      open
      onClose={onClose}
      title="Invite someone"
      description={
        me.smtp_configured
          ? "Planwise emails them a link to set a password. You'll also see the link here."
          : "Email isn't set up, so you'll get a link to send them yourself (for example in chat). It works once, for 72 hours."
      }
      size="lg"
    >
      <form
        className="flex flex-col gap-4"
        onSubmit={(e) => {
          e.preventDefault();
          invite.mutate();
        }}
      >
        <p className="text-sm">
          <strong className="tabular-nums">
            {me.licence.users + me.licence.open_invites} of {me.licence.max_users}
          </strong>{" "}
          staff places used ({me.licence.users} {me.licence.users === 1 ? "person" : "people"}, {me.licence.open_invites}{" "}
          open {me.licence.open_invites === 1 ? "invite" : "invites"}).{" "}
          {me.licence.places_left ? (
            <span className="text-muted-foreground">
              {me.licence.places_left} {me.licence.places_left === 1 ? "place" : "places"} left. Portal-only requesters don&apos;t
              take a place.
            </span>
          ) : (
            <span className="font-medium text-destructive">
              Every staff place is taken: deactivate someone or cancel an invite to free one. You can still invite portal-only
              requesters.
            </span>
          )}
        </p>
        <Field label="Email" hint="Their work email address. They sign in with it." error={errors.email}>
          {(props) => (
            <Input {...props} type="email" value={email} onChange={(e) => setEmail(e.target.value)} required autoFocus />
          )}
        </Field>
        <ChoiceCards
          label="Account type"
          value={accountType}
          onValueChange={(value) => setAccountType(value as AccountType)}
          error={errors.account_type}
          className="sm:grid-cols-2"
          options={[
            { value: "staff", label: "Staff", description: "Works in projects: tasks, boards, documents and time." },
            {
              value: "requester",
              label: "Portal only (requester)",
              description: "Can only raise and follow requests in the help portal. Can't see projects or join one.",
            },
          ]}
        />
        {requester ? null : (
          <div className="grid gap-4 sm:grid-cols-2">
            <Field label="Add to project" optional hint="You can add them to more projects later." error={errors.project_key}>
              {(props) => (
                <NativeSelect {...props} value={projectKey} onChange={(e) => setProjectKey(e.target.value)}>
                  <option value="">No project yet</option>
                  {projects.data?.map((p) => (
                    <option key={p.id} value={p.key}>
                      {p.name} ({p.key})
                    </option>
                  ))}
                </NativeSelect>
              )}
            </Field>
            <Field label="Role" hint={projectKey ? "What they can do in that project." : "Choose a project first."}>
              {(props) => (
                <Select value={role} disabled={!projectKey} onValueChange={(value) => setRole(value as Role)}>
                  <SelectTrigger {...props}>
                    <SelectValue />
                  </SelectTrigger>
                  <SelectContent>
                    {ROLES.map((item) => (
                      <SelectItem key={item.value} value={item.value}>
                        {item.label}
                      </SelectItem>
                    ))}
                  </SelectContent>
                </Select>
              )}
            </Field>
          </div>
        )}
        <Field
          label="Client"
          optional
          hint="The company they belong to, if they are a customer. Requests they raise are filed under this client."
          error={errors.client_id}
        >
          {(props) => (
            <NativeSelect {...props} value={clientId} onChange={(e) => setClientId(e.target.value)}>
              <option value="">No client</option>
              {clients.data?.map((c) => (
                <option key={c.id} value={c.id}>
                  {c.name}
                </option>
              ))}
            </NativeSelect>
          )}
        </Field>
        {requester ? null : (
          <CheckboxField
            label={<span className="font-medium">Make them a Planwise admin</span>}
            hint="They can see every project and manage people."
            checked={makeAdmin}
            onCheckedChange={setMakeAdmin}
          />
        )}
        {invite.error && !Object.keys(errors).length ? <Alert variant="destructive">{errorText(invite.error)}</Alert> : null}
        <FormActions>
          <Button variant="ghost" onClick={onClose}>
            Cancel
          </Button>
          <Button type="submit" disabled={invite.isPending || me.licence.expired || (!requester && !me.licence.places_left)}>
            {invite.isPending ? "Creating…" : "Create invite"}
          </Button>
        </FormActions>
      </form>
    </Modal>
  );
}

function PendingInvites({ invites }: { invites: Invite[] }) {
  const queryClient = useQueryClient();
  const confirm = useConfirm();
  const revoke = useMutation({
    mutationFn: (id: string) => apiDelete(`/admin/invites/${id}`),
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: ["admin", "users"] });
      void queryClient.invalidateQueries({ queryKey: ["me"] }); // places left
    },
  });
  return (
    <Section title="Invites not yet accepted" description="These people have a link but have not set a password yet.">
      {revoke.error ? <Alert variant="destructive">{errorText(revoke.error)}</Alert> : null}
      <ul className="flex flex-col divide-y rounded-lg border bg-card text-sm">
        {invites.map((invite) => (
          <li key={invite.id} className="flex flex-wrap items-center justify-between gap-x-3 gap-y-1 px-3 py-2 sm:px-4">
            <span className="flex min-w-0 flex-col gap-0.5">
              <span className="flex flex-wrap items-center gap-x-2 gap-y-1">
                <span className="font-medium break-all">{invite.email}</span>
                {invite.account_type === "requester" ? <Badge variant="in_progress">Portal only</Badge> : null}
                {invite.make_admin ? <Badge>Admin</Badge> : null}
              </span>
              <span className="text-muted-foreground">
                {invite.project ? `To ${invite.project.name}. ` : ""}
                {invite.client ? `Client: ${invite.client.name}. ` : ""}
                {invite.state === "expired" ? null : `Expires ${formatDateTime(invite.expires_at)}`}
                {invite.state === "expired" ? <Badge variant="warning">Expired</Badge> : null}
              </span>
            </span>
            <Button
              size="sm"
              variant="ghost"
              className="text-destructive hover:text-destructive"
              disabled={revoke.isPending}
              aria-label={`Cancel invite for ${invite.email}`}
              onClick={async () => {
                const ok = await confirm({
                  title: `Cancel the invite for ${invite.email}?`,
                  description: "The link stops working. You can invite them again later.",
                  confirmLabel: "Cancel invite",
                  cancelLabel: "Keep invite",
                  destructive: true,
                });
                if (ok) revoke.mutate(invite.id, { onSuccess: () => notify.success("Invite cancelled.") });
              }}
            >
              Cancel invite
            </Button>
          </li>
        ))}
      </ul>
    </Section>
  );
}

function PeopleTable({ users, onInvite }: { users: AdminUser[]; onInvite: () => void }) {
  const me = useMe();
  const queryClient = useQueryClient();
  const confirm = useConfirm();
  const [resetLink, setResetLink] = useState<{ name: string; link: string } | null>(null);
  const [clientFor, setClientFor] = useState<AdminUser | null>(null);
  const closeResetLink = () => setResetLink(null);
  const closeClient = () => setClientFor(null);
  const refresh = () => {
    void queryClient.invalidateQueries({ queryKey: ["admin", "users"] });
    void queryClient.invalidateQueries({ queryKey: ["me"] }); // places left
  };
  const clients = useClients();
  const update = useMutation({
    mutationFn: ({ id, changes }: { id: string; changes: Partial<AdminUser> & { client_id?: string | null } }) =>
      apiPatch(`/admin/users/${id}`, changes),
    onSuccess: refresh,
  });
  const reset = useMutation({
    mutationFn: (user: AdminUser) =>
      apiPost<{ link: string }>(`/admin/users/${user.id}/reset-link`).then((r) => ({ name: user.display_name, link: r.link })),
    onSuccess: (result) => setResetLink(result),
  });
  const clearLock = useMutation({
    mutationFn: (id: string) => apiPost(`/admin/users/${id}/clear-lock`),
    onSuccess: refresh,
  });
  const error = update.error ?? reset.error ?? clearLock.error;
  const active = users.filter((u) => u.is_active).length;
  const menuLabel = (user: Pick<AdminUser, "display_name">) => `Actions for ${user.display_name}`;

  // Everything an admin can do to one person. Anything that takes access away, or gives a
  // lot of it, asks first.
  const actionsFor = (user: AdminUser): RowAction[] => {
    const actions: RowAction[] = [];
    if (user.sign_in_locked) {
      actions.push({
        label: "Clear sign-in lock",
        icon: <LockOpenIcon aria-hidden />,
        onSelect: () => clearLock.mutate(user.id, { onSuccess: () => notify.success(`${user.display_name} can sign in again.`) }),
      });
    }
    if (user.is_active) {
      actions.push({ label: "Password reset link", icon: <KeyRoundIcon aria-hidden />, onSelect: () => reset.mutate(user) });
    }
    actions.push({ label: "Change client", icon: <Building2Icon aria-hidden />, onSelect: () => setClientFor(user) });
    if (user.id === me.user.id) return actions;
    if (user.account_type !== "requester") {
      actions.push({
        label: user.is_admin ? "Remove admin" : "Make admin",
        icon: user.is_admin ? <ShieldOffIcon aria-hidden /> : <ShieldCheckIcon aria-hidden />,
        disabled: update.isPending,
        onSelect: async () => {
          const ok = await confirm(user.is_admin
              ? {
                  title: `Remove ${user.display_name} as a Planwise admin?`,
                  description: "They keep their account and their projects, but can no longer manage people or see every project.",
                  confirmLabel: "Remove admin",
                }
              : {
                  title: `Make ${user.display_name} a Planwise admin?`,
                  description: "Planwise admins can see every project, manage people and change this server's settings.",
                  confirmLabel: "Make admin",
                },
          );
          if (!ok) return;
          update.mutate(
            { id: user.id, changes: { is_admin: !user.is_admin } },
            { onSuccess: () => notify.success(user.is_admin ? `${user.display_name} is no longer an admin.` : `${user.display_name} is now an admin.`) },
          );
        },
      });
    }
    if (!(user.is_admin || !user.is_active || user.account_type === "requester")) {
      actions.push({
        label: user.ai_access ? "Remove Meetings and AI" : "Allow Meetings and AI",
        icon: <MicIcon aria-hidden />,
        disabled: update.isPending,
        onSelect: async () => {
          if (
            !user.ai_access &&
            !(await confirm({
              title: `Allow Meetings and AI for ${user.display_name}?`,
              description: "Meetings and AI send recordings and text to outside services. Admins always have access.",
              confirmLabel: "Allow",
            }))
          )
            return;
          update.mutate(
            { id: user.id, changes: { ai_access: !user.ai_access } },
            {
              onSuccess: () =>
                notify.success(user.ai_access ? `Meetings and AI removed for ${user.display_name}.` : `${user.display_name} can now use Meetings and AI.`),
            },
          );
        },
      });
    }
    actions.push({
      label: user.is_active ? "Deactivate" : "Reactivate",
      icon: user.is_active ? <UserXIcon aria-hidden /> : <UserCheckIcon aria-hidden />,
      destructive: user.is_active,
      disabled: update.isPending,
      onSelect: async () => {
        if (
          user.is_active &&
          !(await confirm({
            title: `Deactivate ${user.display_name}?`,
            description: "They are signed out and can't sign in. Their tasks, comments and time stay. You can reactivate them later.",
            confirmLabel: "Deactivate",
            destructive: true,
          }))
        )
          return;
        update.mutate(
          { id: user.id, changes: { is_active: !user.is_active } },
          { onSuccess: () => notify.success(user.is_active ? `${user.display_name} deactivated.` : `${user.display_name} reactivated.`) },
        );
      },
    });
    return actions;
  };

  return (
    <Section title="People" description={`${active} active ${active === 1 ? "account" : "accounts"}, ${users.length} in all.`}>
      {error ? <Alert variant="destructive">{errorText(error)}</Alert> : null}
      <DataTable
        caption="People with an account: their last sign-in, how many projects they are in, and their client"
        columns={[
          {
            key: "name",
            header: "Name",
            rowHeader: true,
            sortValue: (user) => user.display_name,
            cell: (user) => (
              <div className="flex min-w-0 items-start gap-2.5">
                <UserAvatar name={user.display_name} size="default" className="mt-0.5" />
                <div className="flex min-w-0 flex-col gap-0.5">
                  <span className="flex flex-wrap items-center gap-x-1.5 gap-y-1">
                    <span className="font-medium break-words">{user.display_name}</span>
                    {user.id === me.user.id ? <span className="text-muted-foreground">(you)</span> : null}
                    {user.is_admin ? <Badge>Admin</Badge> : null}
                    {user.account_type === "requester" ? <Badge variant="in_progress">Portal only</Badge> : null}
                    {user.ai_access && !user.is_admin ? <Badge variant="in_progress">Meetings and AI</Badge> : null}
                    {!user.is_active ? <Badge variant="warning">Deactivated</Badge> : null}
                    {user.sign_in_locked ? <Badge variant="destructive">Sign-in locked</Badge> : null}
                  </span>
                  <span className="text-muted-foreground break-all">{user.email}</span>
                  {/* The columns a phone has no room for, as one more line. */}
                  <span className="text-xs text-muted-foreground md:hidden">
                    {user.last_login_at ? `Last sign-in ${formatDate(user.last_login_at)}` : "Never signed in"}
                    {` · ${user.projects} ${user.projects === 1 ? "project" : "projects"}`}
                    {user.client ? ` · ${user.client.name}` : ""}
                  </span>
                </div>
              </div>
            ),
          },
          {
            key: "last_login",
            header: "Last sign-in",
            hideBelow: "md",
            sortValue: (user) => user.last_login_at,
            cell: (user) => (user.last_login_at ? formatDate(user.last_login_at) : <span className="text-muted-foreground">Never</span>),
          },
          { key: "projects", header: "Projects", align: "right", hideBelow: "md", sortValue: (user) => user.projects, cell: (user) => user.projects },
          {
            key: "client",
            header: "Client",
            hideBelow: "md",
            sortValue: (user) => user.client?.name ?? null,
            cell: (user) => (user.client ? user.client.name : <span className="text-muted-foreground">No client</span>),
          },
        ]}
        rows={users}
        rowKey={(user) => user.id}
        rowActions={(user) => ({ label: menuLabel(user), actions: actionsFor(user) })}
        empty={
          <EmptyState
            icon={<UsersIcon />}
            title="No one has an account yet"
            action={
              <Button onClick={onInvite}>
                <UserPlusIcon aria-hidden />
                Invite someone
              </Button>
            }
          >
            Invite the first person. They get a link to set their own password.
          </EmptyState>
        }
      />
      <Modal
        open={resetLink !== null}
        onClose={closeResetLink}
        title="Password reset link"
        description="Planwise does not email this link. Pass it on yourself, for example in chat."
      >
        {resetLink ? (
          <>
            <CopyLink
              link={resetLink.link}
              label={`Send this link to ${resetLink.name}. It works once, for 24 hours. When they use it, they're signed out everywhere else.`}
            />
            <FormActions>
              <Button onClick={closeResetLink}>Done</Button>
            </FormActions>
          </>
        ) : null}
      </Modal>
      {clientFor ? (
        <ClientDialog
          key={clientFor.id}
          user={clientFor}
          options={clientOptions(clients.data, clientFor.client)}
          pending={update.isPending}
          error={update.error}
          onClose={closeClient}
          onSave={(clientId) =>
            update.mutate(
              { id: clientFor.id, changes: { client_id: clientId || null } },
              {
                onSuccess: () => {
                  closeClient();
                  notify.success(`Client saved for ${clientFor.display_name}.`);
                },
              },
            )
          }
        />
      ) : null}
    </Section>
  );
}

/** The client picker for one person. A dialog with Save, so a slip in a long list changes nothing. */
function ClientDialog({
  user,
  options,
  pending,
  error,
  onClose,
  onSave,
}: {
  user: AdminUser;
  options: { id: string; name: string }[];
  pending: boolean;
  error: unknown;
  onClose: () => void;
  onSave: (clientId: string) => void;
}) {
  const [clientId, setClientId] = useState(user.client?.id ?? "");
  const changed = clientId !== (user.client?.id ?? "");
  return (
    <Modal open onClose={onClose} title={`Client for ${user.display_name}`} size="sm">
      <form
        className="flex flex-col gap-4"
        onSubmit={(e) => {
          e.preventDefault();
          onSave(clientId);
        }}
      >
        <Field
          label="Client"
          // Nothing is saved while a client is being picked; the hint then says what Save will do.
          hint={
            changed
              ? clientChangeQuestion(user.display_name, user.client, options.find((c) => c.id === clientId) ?? null)
              : "The company this person belongs to, if they are a customer. Requests they raise from now on are filed under this client."
          }
        >
          {(props) => (
            <NativeSelect {...props} value={clientId} disabled={pending} onChange={(e) => setClientId(e.target.value)}>
              <option value="">No client</option>
              {options.map((c) => (
                <option key={c.id} value={c.id}>
                  {c.name}
                </option>
              ))}
            </NativeSelect>
          )}
        </Field>
        {error ? <Alert variant="destructive">{errorText(error)}</Alert> : null}
        <FormActions>
          <Button variant="ghost" onClick={onClose}>
            Cancel
          </Button>
          <Button type="submit" disabled={pending || !changed}>
            {pending ? "Saving…" : "Save"}
          </Button>
        </FormActions>
      </form>
    </Modal>
  );
}
