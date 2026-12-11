"use client";

/** Teams: named groups of people, so a project admin can add a whole team at once. */
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { PencilIcon, PlusIcon, Trash2Icon, UsersIcon } from "lucide-react";
import { useId, useState } from "react";

import { useConfirm } from "@/components/confirm-dialog";
import { RowActions } from "@/components/data-table";
import { Field, FormActions } from "@/components/form";
import { Modal } from "@/components/modal";
import { CardGridSkeleton, EmptyState, ErrorState } from "@/components/page";
import { PageIntro } from "@/components/page-intro";
import { focusRowMenu } from "@/components/row-menu-focus";
import { Alert } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { Card, CardAction, CardContent, CardDescription, CardHeader, CardTitle } from "@/components/ui/card";
import { Checkbox } from "@/components/ui/checkbox";
import { Input } from "@/components/ui/input";
import { Skeleton } from "@/components/ui/skeleton";
import { UserAvatar } from "@/components/user-avatar";
import { apiDelete, apiGet, apiPatch, apiPost, errorText, fieldErrors } from "@/lib/api";
import { directoryCut, useDirectory } from "@/lib/directory";
import { notify } from "@/lib/notify";
import type { Team } from "@/lib/types";

export default function TeamsPage() {
  const queryClient = useQueryClient();
  const confirm = useConfirm();
  const teams = useQuery({ queryKey: ["teams"], queryFn: () => apiGet<Team[]>("/teams") });
  const [editing, setEditing] = useState<Team | "new" | null>(null);
  const refresh = () => void queryClient.invalidateQueries({ queryKey: ["teams"] });
  const remove = useMutation({ mutationFn: (id: string) => apiDelete(`/teams/${id}`), onSuccess: refresh });

  const newTeam = (
    <Button onClick={() => setEditing("new")}>
      <PlusIcon aria-hidden />
      New team
    </Button>
  );
  return (
    <div className="flex min-w-0 flex-col gap-4">
      <PageIntro actions={newTeam}>
        A team is a list of people, such as a department. Project admins add a whole team from the project&apos;s Members settings.
      </PageIntro>
      {remove.error ? <Alert variant="destructive">{errorText(remove.error)}</Alert> : null}
      {teams.isPending ? (
        <CardGridSkeleton cards={4} className="xl:grid-cols-2" />
      ) : teams.error ? (
        <ErrorState error={teams.error} onRetry={() => void teams.refetch()} />
      ) : teams.data.length === 0 ? (
        <EmptyState icon={<UsersIcon />} title="No teams yet" action={newTeam}>
          Create a team for each department or working group. A project admin can then add everyone in it to a project in one go.
        </EmptyState>
      ) : (
        <ul className="grid gap-4 md:grid-cols-2">
          {teams.data.map((team) => (
            <li key={team.id} className="min-w-0">
              <Card className="h-full">
                <CardHeader>
                  <CardTitle>{team.name}</CardTitle>
                  <CardDescription>
                    {team.members.length === 1 ? "1 person" : `${team.members.length} people`}
                    {team.description ? ` · ${team.description}` : ""}
                  </CardDescription>
                  <CardAction>
                    <RowActions
                      label={`Actions for ${team.name}`}
                      actions={[
                        { label: "Edit", icon: <PencilIcon aria-hidden />, onSelect: () => setEditing(team) },
                        {
                          label: "Delete",
                          icon: <Trash2Icon aria-hidden />,
                          destructive: true,
                          disabled: remove.isPending,
                          onSelect: async () => {
                            const ok = await confirm({
                              title: `Delete the team ${team.name}?`,
                              description: "Only the list is deleted. Its people keep their accounts and stay in the projects they were added to.",
                              confirmLabel: "Delete",
                              destructive: true,
                            });
                            if (ok) remove.mutate(team.id, { onSuccess: () => notify.success(`Team ${team.name} deleted.`) });
                            else focusRowMenu(`Actions for ${team.name}`);
                          },
                        },
                      ]}
                    />
                  </CardAction>
                </CardHeader>
                <CardContent>
                  {team.members.length ? (
                    <ul className="flex flex-wrap gap-x-3 gap-y-1.5 text-sm">
                      {team.members.map((m) => (
                        <li key={m.id} className="flex min-w-0 items-center gap-1.5">
                          <UserAvatar name={m.display_name} />
                          <span className="truncate">{m.display_name}</span>
                        </li>
                      ))}
                    </ul>
                  ) : (
                    <p className="text-sm text-muted-foreground">No one yet. Edit the team to add people.</p>
                  )}
                </CardContent>
              </Card>
            </li>
          ))}
        </ul>
      )}
      {editing ? (
        <TeamDialog
          team={editing === "new" ? undefined : editing}
          onClose={() => {
            // Opened from a card's menu: hand the focus back to that menu button.
            if (editing !== "new") focusRowMenu(`Actions for ${editing.name}`);
            setEditing(null);
          }}
          onDone={refresh}
        />
      ) : null}
    </div>
  );
}

function TeamDialog({ team, onClose, onDone }: { team?: Team; onClose: () => void; onDone: () => void }) {
  const people = useDirectory();
  // Members who are not in the list (deactivated since they were added) keep a checkbox,
  // so they can still be taken off the team.
  const listed = new Set(people.data?.people.map((person) => person.id));
  const unlisted = people.data ? (team?.members ?? []).filter((member) => !listed.has(member.id)) : [];
  const cut = directoryCut(people.data);
  const [name, setName] = useState(team?.name ?? "");
  const [description, setDescription] = useState(team?.description ?? "");
  const [chosen, setChosen] = useState<Set<string>>(new Set(team?.members.map((m) => m.id)));
  const save = useMutation({
    mutationFn: () => {
      const body = { name, description, user_ids: [...chosen] };
      return team ? apiPatch(`/teams/${team.id}`, body) : apiPost("/teams", body);
    },
    onSuccess: () => {
      onDone();
      onClose();
      notify.success(team ? "Team saved." : `Team ${name} created.`);
    },
  });
  const errors = fieldErrors(save.error);
  const id = useId();
  return (
    <Modal
      open
      onClose={onClose}
      title={team ? "Edit team" : "New team"}
      description="Adding or removing someone here does not change the projects they are already in."
    >
      <form
        className="flex flex-col gap-4"
        onSubmit={(e) => {
          e.preventDefault();
          save.mutate();
        }}
      >
        <Field label="Name" hint="For example: Marketing" error={errors.name}>
          {(p) => <Input {...p} value={name} maxLength={120} onChange={(e) => setName(e.target.value)} required autoFocus />}
        </Field>
        <Field label="Description" optional>
          {(p) => <Input {...p} value={description} maxLength={500} onChange={(e) => setDescription(e.target.value)} />}
        </Field>
        <fieldset className="flex min-w-0 flex-col gap-1.5" aria-describedby={errors.user_ids ? `${id}-error` : undefined}>
          <legend className="mb-1.5 flex w-full items-center justify-between gap-2 text-sm font-medium">
            People
            <span className="font-normal text-muted-foreground">{chosen.size} chosen</span>
          </legend>
          <div className="max-h-56 overflow-y-auto rounded-md border p-1">
            {people.isPending ? (
              <div role="status" aria-busy="true" className="flex flex-col gap-2 p-2">
                <span className="sr-only">Loading people</span>
                <Skeleton className="h-5 w-3/5" />
                <Skeleton className="h-5 w-2/5" />
                <Skeleton className="h-5 w-1/2" />
              </div>
            ) : null}
            {[...(people.data?.people ?? []), ...unlisted.map((member) => ({ ...member, email: "" }))].map((person) => (
              <label
                key={person.id}
                htmlFor={`${id}-${person.id}`}
                className="flex min-h-9 cursor-pointer items-center gap-2.5 rounded-sm px-2 py-1 text-sm hover:bg-accent has-focus-visible:bg-accent"
              >
                <Checkbox
                  id={`${id}-${person.id}`}
                  checked={chosen.has(person.id)}
                  onCheckedChange={(checked) =>
                    setChosen((prev) => {
                      const next = new Set(prev);
                      if (checked === true) next.add(person.id);
                      else next.delete(person.id);
                      return next;
                    })
                  }
                />
                <span className="flex min-w-0 flex-wrap gap-x-2">
                  <span>{person.display_name}</span>
                  <span className="break-all text-muted-foreground">{person.email}</span>
                </span>
              </label>
            ))}
          </div>
          {cut ? <p className="text-sm text-muted-foreground">{cut}</p> : null}
          {errors.user_ids ? (
            <p id={`${id}-error`} role="alert" className="text-sm text-destructive">
              {errors.user_ids}
            </p>
          ) : null}
        </fieldset>
        {save.error && !Object.keys(errors).length ? <Alert variant="destructive">{errorText(save.error)}</Alert> : null}
        <FormActions>
          <Button variant="ghost" onClick={onClose}>
            Cancel
          </Button>
          <Button type="submit" disabled={save.isPending}>
            {save.isPending ? "Saving…" : team ? "Save" : "Create team"}
          </Button>
        </FormActions>
      </form>
    </Modal>
  );
}
