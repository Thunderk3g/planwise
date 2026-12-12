"use client";

/** Teams: named groups of people, so a project admin can add a whole team at once. */
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";

import { EmptyState, ErrorState, Loading } from "@/components/page";
import { Alert } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { Card, CardContent } from "@/components/ui/card";
import { Dialog } from "@/components/ui/dialog";
import { Field, Input } from "@/components/ui/input";
import { apiDelete, apiGet, apiPatch, apiPost, errorText, fieldErrors } from "@/lib/api";
import { directoryCut, useDirectory } from "@/lib/directory";
import type { Team } from "@/lib/types";

export default function TeamsPage() {
  const queryClient = useQueryClient();
  const teams = useQuery({ queryKey: ["teams"], queryFn: () => apiGet<Team[]>("/teams") });
  const [editing, setEditing] = useState<Team | "new" | null>(null);
  const refresh = () => void queryClient.invalidateQueries({ queryKey: ["teams"] });
  const remove = useMutation({ mutationFn: (id: string) => apiDelete(`/teams/${id}`), onSuccess: refresh });

  if (teams.isPending) return <Loading />;
  if (teams.error) return <ErrorState error={teams.error} />;
  return (
    <div className="flex flex-col gap-4">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <p className="text-sm text-muted-foreground">
          A team is a list of people, such as a department. Project admins add a whole team from the project&apos;s Members settings.
        </p>
        <Button onClick={() => setEditing("new")}>New team</Button>
      </div>
      {remove.error ? <Alert tone="danger">{errorText(remove.error)}</Alert> : null}
      {teams.data.length === 0 ? (
        <EmptyState title="No teams yet">Create a team for each department or working group.</EmptyState>
      ) : (
        <div className="grid gap-4 md:grid-cols-2">
          {teams.data.map((team) => (
            <Card key={team.id}>
              <CardContent className="flex flex-col gap-2 pt-4 sm:pt-5">
                <div className="flex items-start justify-between gap-2">
                  <div>
                    <h2 className="text-lg font-semibold">{team.name}</h2>
                    {team.description ? <p className="text-sm text-muted-foreground">{team.description}</p> : null}
                  </div>
                  <span className="flex gap-1">
                    <Button size="sm" variant="outline" onClick={() => setEditing(team)}>
                      Edit
                    </Button>
                    <Button size="sm" variant="ghost" disabled={remove.isPending} onClick={() => remove.mutate(team.id)}>
                      Delete
                    </Button>
                  </span>
                </div>
                <p className="text-sm">
                  {team.members.length ? team.members.map((m) => m.display_name).join(", ") : <span className="text-muted-foreground">No one yet.</span>}
                </p>
              </CardContent>
            </Card>
          ))}
        </div>
      )}
      {editing ? <TeamDialog team={editing === "new" ? undefined : editing} onClose={() => setEditing(null)} onDone={refresh} /> : null}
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
    },
  });
  const errors = fieldErrors(save.error);
  return (
    <Dialog open onClose={onClose} title={team ? "Edit team" : "New team"}>
      <form
        className="flex flex-col gap-3"
        onSubmit={(e) => {
          e.preventDefault();
          save.mutate();
        }}
      >
        <Field label="Name" error={errors.name}>
          {(p) => <Input {...p} value={name} maxLength={120} onChange={(e) => setName(e.target.value)} required autoFocus />}
        </Field>
        <Field label="Description (optional)">{(p) => <Input {...p} value={description} maxLength={500} onChange={(e) => setDescription(e.target.value)} />}</Field>
        <fieldset className="flex flex-col gap-1">
          <legend className="mb-1 text-sm font-medium">People</legend>
          <div className="max-h-56 overflow-y-auto rounded-md border p-2">
            {[...(people.data?.people ?? []), ...unlisted.map((member) => ({ ...member, email: "" }))].map((person) => (
              <label key={person.id} className="flex items-center gap-2 rounded px-1 py-1 text-sm hover:bg-accent">
                <input
                  type="checkbox"
                  checked={chosen.has(person.id)}
                  onChange={(e) =>
                    setChosen((prev) => {
                      const next = new Set(prev);
                      if (e.target.checked) next.add(person.id);
                      else next.delete(person.id);
                      return next;
                    })
                  }
                />
                {person.display_name} <span className="text-muted-foreground">{person.email}</span>
              </label>
            ))}
          </div>
          {cut ? <p className="text-sm text-muted-foreground">{cut}</p> : null}
          {errors.user_ids ? <p className="text-sm text-danger">{errors.user_ids}</p> : null}
        </fieldset>
        {save.error && !Object.keys(errors).length ? <Alert tone="danger">{errorText(save.error)}</Alert> : null}
        <div className="flex justify-end gap-2">
          <Button variant="ghost" onClick={onClose}>
            Cancel
          </Button>
          <Button type="submit" disabled={save.isPending}>
            {team ? "Save" : "Create team"}
          </Button>
        </div>
      </form>
    </Dialog>
  );
}
