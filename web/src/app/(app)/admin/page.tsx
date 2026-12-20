"use client";

import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";

import { ChoiceSelect } from "@/components/commit-inputs";
import { CopyLink } from "@/components/copy-link";
import { ErrorState, Loading } from "@/components/page";
import { useMe } from "@/components/session";
import { clientOptions, useClients } from "@/components/tickets/client-data";
import { Alert } from "@/components/ui/alert";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import { Dialog } from "@/components/ui/dialog";
import { Field, Input, Select } from "@/components/ui/input";
import { apiDelete, apiGet, apiPatch, apiPost, errorText, fieldErrors } from "@/lib/api";
import { confirmThen } from "@/lib/confirm";
import { formatDate, formatDateTime } from "@/lib/format";
import { clientChangeQuestion } from "@/lib/tickets";
import type { AccountType, AdminUser, Invite, Project, Role } from "@/lib/types";

type PeopleData = { users: AdminUser[]; invites: Invite[] };

export default function AdminPeoplePage() {
  const people = useQuery({ queryKey: ["admin", "users"], queryFn: () => apiGet<PeopleData>("/admin/users") });
  return (
    <div className="flex flex-col gap-4">
      <InviteCard />
      {people.isPending ? (
        <Loading />
      ) : people.error ? (
        <ErrorState error={people.error} />
      ) : (
        <>
          {people.data.invites.length ? <PendingInvites invites={people.data.invites} /> : null}
          <PeopleTable users={people.data.users} />
        </>
      )}
    </div>
  );
}

function InviteCard() {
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

  return (
    <Card>
      <CardHeader>
        <CardTitle>Invite someone</CardTitle>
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
            <span className="font-medium text-danger">
              Every staff place is taken: deactivate someone or cancel an invite to free one. You can still invite portal-only
              requesters.
            </span>
          )}
        </p>
        <p className="text-sm text-muted-foreground">
          {me.smtp_configured
            ? "Planwise emails them a link. You'll also see the link here."
            : "Email isn't set up, so send them the link yourself (for example in chat). It works once, for 72 hours."}
        </p>
      </CardHeader>
      <CardContent className="flex flex-col gap-4">
        <form
          className={
            requester
              ? "grid gap-3 md:grid-cols-[2fr_1.5fr_1.5fr_auto] md:items-end"
              : "grid gap-3 md:grid-cols-[2fr_1.5fr_1.5fr_1fr_1.5fr_auto] md:items-end"
          }
          onSubmit={(e) => {
            e.preventDefault();
            invite.mutate();
          }}
        >
          <Field label="Email" error={errors.email}>
            {(props) => (
              <Input {...props} type="email" value={email} onChange={(e) => setEmail(e.target.value)} required />
            )}
          </Field>
          <Field label="Account type" error={errors.account_type}>
            {(props) => (
              <Select {...props} value={accountType} onChange={(e) => setAccountType(e.target.value as AccountType)}>
                <option value="staff">Staff</option>
                <option value="requester">Portal only (requester)</option>
              </Select>
            )}
          </Field>
          {requester ? null : (
            <>
              <Field label="Add to project (optional)" error={errors.project_key}>
                {(props) => (
                  <Select {...props} value={projectKey} onChange={(e) => setProjectKey(e.target.value)}>
                    <option value="">No project yet</option>
                    {projects.data?.map((p) => (
                      <option key={p.id} value={p.key}>
                        {p.name} ({p.key})
                      </option>
                    ))}
                  </Select>
                )}
              </Field>
              <Field label="Role">
                {(props) => (
                  <Select {...props} value={role} disabled={!projectKey} onChange={(e) => setRole(e.target.value as Role)}>
                    <option value="viewer">View only</option>
                    <option value="member">Member</option>
                    <option value="admin">Project admin</option>
                  </Select>
                )}
              </Field>
            </>
          )}
          <Field label="Client (optional)" error={errors.client_id}>
            {(props) => (
              <Select {...props} value={clientId} onChange={(e) => setClientId(e.target.value)}>
                <option value="">No client</option>
                {clients.data?.map((c) => (
                  <option key={c.id} value={c.id}>
                    {c.name}
                  </option>
                ))}
              </Select>
            )}
          </Field>
          <Button type="submit" disabled={invite.isPending || me.licence.expired || (!requester && !me.licence.places_left)}>
            Create invite
          </Button>
          {requester ? (
            <p className="text-sm text-muted-foreground md:col-span-4">
              They can only raise and follow requests in the help portal. They can&apos;t see projects or join one.
            </p>
          ) : (
            <label className="flex items-center gap-2 text-sm md:col-span-6">
              <input type="checkbox" checked={makeAdmin} onChange={(e) => setMakeAdmin(e.target.checked)} />
              Make them a Planwise admin (they can see every project and manage people)
            </label>
          )}
        </form>
        {invite.error && !Object.keys(errors).length ? <Alert tone="danger">{errorText(invite.error)}</Alert> : null}
        {invite.data ? (
          <CopyLink
            link={invite.data.link}
            label={
              invite.data.emailed
                ? `Invite emailed to ${invite.data.invite.email}. The link is also here:`
                : `Send this link to ${invite.data.invite.email}:`
            }
          />
        ) : null}
      </CardContent>
    </Card>
  );
}

function PendingInvites({ invites }: { invites: Invite[] }) {
  const queryClient = useQueryClient();
  const revoke = useMutation({
    mutationFn: (id: string) => apiDelete(`/admin/invites/${id}`),
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: ["admin", "users"] });
      void queryClient.invalidateQueries({ queryKey: ["me"] }); // places left
    },
  });
  return (
    <Card>
      <CardHeader>
        <CardTitle>Invites not yet accepted</CardTitle>
      </CardHeader>
      <CardContent>
        <ul className="flex flex-col divide-y">
          {invites.map((invite) => (
            <li key={invite.id} className="flex flex-wrap items-center justify-between gap-2 py-2 text-sm">
              <span>
                {invite.email}
                {invite.project ? <span className="text-muted-foreground"> to {invite.project.name}</span> : null}
                {invite.client ? <span className="text-muted-foreground"> ({invite.client.name})</span> : null}
                {invite.account_type === "requester" ? <Badge className="ml-2">Portal only</Badge> : null}
              </span>
              <span className="flex items-center gap-2">
                {invite.state === "expired" ? (
                  <Badge tone="warn">Expired</Badge>
                ) : (
                  <span className="text-muted-foreground">Expires {formatDateTime(invite.expires_at)}</span>
                )}
                <Button size="sm" variant="ghost" disabled={revoke.isPending} onClick={() => revoke.mutate(invite.id)}>
                  Cancel invite
                </Button>
              </span>
            </li>
          ))}
        </ul>
      </CardContent>
    </Card>
  );
}

function PeopleTable({ users }: { users: AdminUser[] }) {
  const me = useMe();
  const queryClient = useQueryClient();
  const [resetLink, setResetLink] = useState<{ name: string; link: string } | null>(null);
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

  return (
    <Card>
      <CardHeader>
        <CardTitle>People ({users.filter((u) => u.is_active).length} active)</CardTitle>
      </CardHeader>
      <CardContent className="flex flex-col gap-3">
        {error ? <Alert tone="danger">{errorText(error)}</Alert> : null}
        <div className="overflow-x-auto">
          <table className="w-full text-left text-sm">
            <thead className="text-muted-foreground">
              <tr className="border-b">
                <th className="py-2 pr-3 font-medium">Name</th>
                <th className="py-2 pr-3 font-medium">Last sign-in</th>
                <th className="py-2 pr-3 font-medium">Projects</th>
                <th className="py-2 pr-3 font-medium">Client</th>
                <th className="py-2 font-medium">Actions</th>
              </tr>
            </thead>
            <tbody>
              {users.map((user) => (
                <tr key={user.id} className="border-b align-top last:border-0">
                  <td className="py-2 pr-3">
                    <div className="font-medium">
                      {user.display_name}{" "}
                      {user.is_admin ? <Badge>Admin</Badge> : null}{" "}
                      {user.account_type === "requester" ? <Badge tone="in_progress">Portal only</Badge> : null}{" "}
                      {user.ai_access && !user.is_admin ? <Badge tone="in_progress">Meetings and AI</Badge> : null}{" "}
                      {!user.is_active ? <Badge tone="warn">Deactivated</Badge> : null}{" "}
                      {user.sign_in_locked ? <Badge tone="danger">Sign-in locked</Badge> : null}
                    </div>
                    <div className="text-muted-foreground">{user.email}</div>
                  </td>
                  <td className="py-2 pr-3 whitespace-nowrap">{user.last_login_at ? formatDate(user.last_login_at) : "Never"}</td>
                  <td className="py-2 pr-3">{user.projects}</td>
                  <td className="py-2 pr-3">
                    <ChoiceSelect
                      aria-label={`Client for ${user.display_name}`}
                      className="h-9 w-44 py-1"
                      value={user.client?.id ?? ""}
                      disabled={update.isPending}
                      // One choice, once it has settled (not one save per arrow key), and only after a yes:
                      // the client decides which company the person's requests are filed under.
                      onChoose={(id) =>
                        confirmThen(
                          clientChangeQuestion(user.display_name, user.client, clients.data?.find((c) => c.id === id) ?? null),
                          () => update.mutate({ id: user.id, changes: { client_id: id || null } }),
                        )
                      }
                    >
                      <option value="">No client</option>
                      {clientOptions(clients.data, user.client).map((c) => (
                        <option key={c.id} value={c.id}>
                          {c.name}
                        </option>
                      ))}
                    </ChoiceSelect>
                  </td>
                  <td className="py-2">
                    <div className="flex flex-wrap gap-1">
                      {user.sign_in_locked ? (
                        <Button size="sm" variant="outline" onClick={() => clearLock.mutate(user.id)}>
                          Clear sign-in lock
                        </Button>
                      ) : null}
                      {user.is_active ? (
                        <Button size="sm" variant="outline" onClick={() => reset.mutate(user)}>
                          Password reset link
                        </Button>
                      ) : null}
                      {user.id !== me.user.id ? (
                        <>
                          {user.account_type === "requester" ? null : (
                            <Button
                              size="sm"
                              variant="ghost"
                              disabled={update.isPending}
                              onClick={() =>
                                confirmThen(
                                  user.is_admin
                                    ? `Remove admin rights from ${user.display_name}?`
                                    : `Make ${user.display_name} an admin? Admins see every project and manage all accounts.`,
                                  () => update.mutate({ id: user.id, changes: { is_admin: !user.is_admin } }),
                                )
                              }
                            >
                              {user.is_admin ? "Remove admin" : "Make admin"}
                            </Button>
                          )}
                          {user.is_admin || !user.is_active || user.account_type === "requester" ? null : (
                            <Button
                              size="sm"
                              variant="ghost"
                              title="Meetings and AI send recordings and text to outside services. Admins always have access."
                              disabled={update.isPending}
                              onClick={() =>
                                user.ai_access
                                  ? update.mutate({ id: user.id, changes: { ai_access: false } })
                                  : confirmThen(
                                      `Allow Meetings and AI for ${user.display_name}? Recordings and text they submit go to outside services.`,
                                      () => update.mutate({ id: user.id, changes: { ai_access: true } }),
                                    )
                              }
                            >
                              {user.ai_access ? "Remove Meetings and AI" : "Allow Meetings and AI"}
                            </Button>
                          )}
                          <Button
                            size="sm"
                            variant="ghost"
                            disabled={update.isPending}
                            onClick={() =>
                              user.is_active
                                ? confirmThen(`Deactivate ${user.display_name}? They are signed out and cannot sign in.`, () =>
                                    update.mutate({ id: user.id, changes: { is_active: false } }),
                                  )
                                : update.mutate({ id: user.id, changes: { is_active: true } })
                            }
                          >
                            {user.is_active ? "Deactivate" : "Reactivate"}
                          </Button>
                        </>
                      ) : null}
                    </div>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </CardContent>
      <Dialog open={resetLink !== null} onClose={() => setResetLink(null)} title="Password reset link">
        {resetLink ? (
          <>
            <CopyLink
              link={resetLink.link}
              label={`Send this link to ${resetLink.name}. It works once, for 24 hours. When they use it, they're signed out everywhere else.`}
            />
            <div className="flex justify-end">
              <Button onClick={() => setResetLink(null)}>Done</Button>
            </div>
          </>
        ) : null}
      </Dialog>
    </Card>
  );
}
