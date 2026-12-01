"use client";

import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import Link from "next/link";
import { useRouter } from "next/navigation";
import { useState } from "react";

import { EmptyState, ErrorState, Loading, PageHeader } from "@/components/page";
import { useMe } from "@/components/session";
import { Alert } from "@/components/ui/alert";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Dialog } from "@/components/ui/dialog";
import { Field, Input, Textarea } from "@/components/ui/input";
import { apiGet, apiPost, errorText, fieldErrors } from "@/lib/api";
import type { Project } from "@/lib/types";

const ROLE_LABEL = { admin: "Project admin", member: "Member", viewer: "View only" } as const;

export default function ProjectsPage() {
  const me = useMe();
  const [showArchived, setShowArchived] = useState(false);
  const [creating, setCreating] = useState(false);
  const projects = useQuery({
    queryKey: ["projects", { archived: showArchived }],
    queryFn: () => apiGet<Project[]>(`/projects?include_archived=${showArchived}`),
  });

  return (
    <>
      <PageHeader
        title="Projects"
        description="Each team works in its own project."
        actions={
          <>
            <label className="flex items-center gap-2 text-sm">
              <input
                type="checkbox"
                checked={showArchived}
                onChange={(e) => setShowArchived(e.target.checked)}
              />
              Show archived
            </label>
            {me.user.is_admin ? <Button onClick={() => setCreating(true)}>New project</Button> : null}
          </>
        }
      />
      {projects.isPending ? (
        <Loading />
      ) : projects.error ? (
        <ErrorState error={projects.error} />
      ) : projects.data.length === 0 ? (
        <EmptyState
          title="No projects yet"
          action={me.user.is_admin ? <Button onClick={() => setCreating(true)}>Create the first project</Button> : null}
        >
          {me.user.is_admin
            ? "Create a project for each team. You can then invite people and add them as members."
            : "You're not a member of any project yet. Ask your team lead or a TaskHub admin to add you."}
        </EmptyState>
      ) : (
        <ul className="grid gap-4 sm:grid-cols-2 lg:grid-cols-3">
          {projects.data.map((project) => (
            <li key={project.id}>
              <Link
                href={`/p/${project.key}`}
                className="flex h-full flex-col gap-2 rounded-lg border bg-card p-5 shadow-sm transition-colors hover:border-ring"
              >
                <div className="flex items-center justify-between gap-2">
                  <span className="font-mono text-sm text-muted-foreground">{project.key}</span>
                  <div className="flex gap-1">
                    {project.is_archived ? <Badge tone="warn">Archived</Badge> : null}
                    {project.role ? <Badge>{ROLE_LABEL[project.role]}</Badge> : null}
                  </div>
                </div>
                <h2 className="text-lg font-semibold">{project.name}</h2>
                {project.description ? (
                  <p className="line-clamp-2 text-sm text-muted-foreground">{project.description}</p>
                ) : null}
                <p className="mt-auto text-sm text-muted-foreground">
                  {project.open_issues ?? 0} open {project.open_issues === 1 ? "item" : "items"}
                </p>
              </Link>
            </li>
          ))}
        </ul>
      )}
      <CreateProjectDialog open={creating} onClose={() => setCreating(false)} />
    </>
  );
}

function CreateProjectDialog({ open, onClose }: { open: boolean; onClose: () => void }) {
  const router = useRouter();
  const queryClient = useQueryClient();
  const [key, setKey] = useState("");
  const [name, setName] = useState("");
  const [description, setDescription] = useState("");
  const create = useMutation({
    mutationFn: () => apiPost<Project>("/projects", { key, name, description }),
    onSuccess: (project) => {
      void queryClient.invalidateQueries({ queryKey: ["projects"] });
      onClose();
      router.push(`/p/${project.key}/settings?tab=members`);
    },
  });
  const errors = fieldErrors(create.error);

  return (
    <Dialog open={open} onClose={onClose} title="New project">
      <form
        className="flex flex-col gap-4"
        onSubmit={(e) => {
          e.preventDefault();
          create.mutate();
        }}
      >
        {create.error && !Object.keys(errors).length ? <Alert tone="danger">{errorText(create.error)}</Alert> : null}
        <Field label="Name" hint="For example: Marketing" error={errors.name}>
          {(props) => <Input {...props} value={name} onChange={(e) => setName(e.target.value)} required autoFocus />}
        </Field>
        <Field
          label="Key"
          hint="2 to 10 capital letters or digits. It starts every item number (MKT-42) and can't be changed later."
          error={errors.key}
        >
          {(props) => (
            <Input
              {...props}
              value={key}
              maxLength={10}
              onChange={(e) => setKey(e.target.value.toUpperCase().replace(/[^A-Z0-9]/g, ""))}
              required
              className="font-mono"
            />
          )}
        </Field>
        <Field label="Description (optional)" error={errors.description}>
          {(props) => <Textarea {...props} value={description} onChange={(e) => setDescription(e.target.value)} />}
        </Field>
        <div className="flex justify-end gap-2">
          <Button variant="ghost" onClick={onClose}>
            Cancel
          </Button>
          <Button type="submit" disabled={create.isPending}>
            Create project
          </Button>
        </div>
      </form>
    </Dialog>
  );
}
