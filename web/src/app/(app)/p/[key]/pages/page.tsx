"use client";

/** Project pages: short articles written in Markdown (plans, meeting notes, checklists). */
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import Link from "next/link";
import { useRouter, useSearchParams } from "next/navigation";
import { useState } from "react";

import { Markdown } from "@/components/issue/bits";
import { MarkdownEditor } from "@/components/markdown-editor";
import { EmptyState, ErrorState, Loading } from "@/components/page";
import { useProject } from "@/components/project/context";
import { activePeople, useMembers } from "@/components/project/data";
import { Alert } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { Field, Input } from "@/components/ui/input";
import { apiDelete, apiGet, apiPatch, apiPost, errorText, fieldErrors } from "@/lib/api";
import { confirmThen } from "@/lib/confirm";
import { formatDate } from "@/lib/format";
import type { WikiPage } from "@/lib/types";
import { cn } from "@/lib/utils";

export default function PagesPage() {
  const { project, canWrite, isAdmin } = useProject();
  const router = useRouter();
  const params = useSearchParams();
  const queryClient = useQueryClient();
  const listKey = ["project", project.key, "pages"];
  const pages = useQuery({ queryKey: listKey, queryFn: () => apiGet<WikiPage[]>(`/projects/${project.key}/pages`) });
  const [mode, setMode] = useState<"read" | "new" | "edit">("read");
  const selected = params.get("page") ?? pages.data?.[0]?.id ?? null;
  const page = useQuery({
    queryKey: [...listKey, selected],
    queryFn: () => apiGet<WikiPage>(`/projects/${project.key}/pages/${selected}`),
    enabled: !!selected,
  });
  const open = (id: string | null) => {
    setMode("read");
    router.replace(id ? `/p/${project.key}/pages?page=${id}` : `/p/${project.key}/pages`);
  };
  const remove = useMutation({
    mutationFn: (id: string) => apiDelete(`/projects/${project.key}/pages/${id}`),
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: listKey });
      open(null);
    },
  });

  if (pages.isPending) return <Loading />;
  if (pages.error) return <ErrorState error={pages.error} />;
  if (mode === "new") {
    return (
      <PageForm
        onCancel={() => setMode("read")}
        onSaved={(saved) => {
          void queryClient.invalidateQueries({ queryKey: listKey });
          open(saved.id);
        }}
      />
    );
  }
  if (!pages.data.length) {
    return (
      <EmptyState title="No pages yet" action={canWrite ? <Button onClick={() => setMode("new")}>Write the first page</Button> : null}>
        Pages hold what the team needs to read more than once: the plan, meeting notes, a checklist.
      </EmptyState>
    );
  }
  return (
    <div className="grid gap-6 md:grid-cols-[16rem_minmax(0,1fr)]">
      <nav aria-label="Pages" className="flex flex-col gap-1">
        {canWrite ? (
          <Button className="mb-2" onClick={() => setMode("new")}>
            New page
          </Button>
        ) : null}
        {pages.data.map((item) => (
          <Link
            key={item.id}
            href={`/p/${project.key}/pages?page=${item.id}`}
            aria-current={item.id === selected ? "page" : undefined}
            onClick={() => setMode("read")}
            className={cn("rounded-md px-3 py-2 text-sm hover:bg-accent", item.id === selected && "bg-accent font-medium")}
          >
            {item.title}
          </Link>
        ))}
      </nav>
      <div className="min-w-0">
        {page.isPending ? (
          <Loading />
        ) : page.error ? (
          <ErrorState error={page.error} what="this page" />
        ) : mode === "edit" ? (
          <PageForm
            page={page.data}
            onCancel={() => setMode("read")}
            onSaved={(saved) => {
              queryClient.setQueryData([...listKey, saved.id], saved);
              void queryClient.invalidateQueries({ queryKey: listKey });
              setMode("read");
            }}
          />
        ) : (
          <article className="flex flex-col gap-4">
            <header className="flex flex-wrap items-start justify-between gap-2">
              <div>
                <h2 className="text-2xl font-bold tracking-tight">{page.data.title}</h2>
                <p className="text-sm text-muted-foreground">
                  Last changed by {page.data.updated_by?.display_name ?? "someone"} on {formatDate(page.data.updated_at)}
                </p>
              </div>
              <div className="flex gap-2">
                {canWrite ? (
                  <Button variant="outline" size="sm" onClick={() => setMode("edit")}>
                    Edit
                  </Button>
                ) : null}
                {isAdmin && !project.is_archived ? (
                  <Button variant="ghost" size="sm" disabled={remove.isPending} onClick={() => confirmThen(`Delete the page “${page.data.title}”?`, () => remove.mutate(page.data.id))}>
                    Delete
                  </Button>
                ) : null}
              </div>
            </header>
            {remove.error ? <Alert tone="danger">{errorText(remove.error)}</Alert> : null}
            <Markdown html={page.data.body_html ?? ""} />
          </article>
        )}
      </div>
    </div>
  );
}

function PageForm({ page, onCancel, onSaved }: { page?: WikiPage; onCancel: () => void; onSaved: (page: WikiPage) => void }) {
  const { project } = useProject();
  const members = useMembers(project.key);
  const [title, setTitle] = useState(page?.title ?? "");
  const [body, setBody] = useState(page?.body_md ?? "");
  const save = useMutation({
    mutationFn: () =>
      page
        ? apiPatch<WikiPage>(`/projects/${project.key}/pages/${page.id}`, { title, body_md: body })
        : apiPost<WikiPage>(`/projects/${project.key}/pages`, { title, body_md: body }),
    onSuccess: onSaved,
  });
  const errors = fieldErrors(save.error);
  return (
    <form
      className="flex max-w-3xl flex-col gap-4"
      onSubmit={(e) => {
        e.preventDefault();
        save.mutate();
      }}
    >
      <h2 className="text-lg font-semibold">{page ? "Edit page" : "New page"}</h2>
      <Field label="Title" error={errors.title}>
        {(p) => <Input {...p} value={title} maxLength={200} onChange={(e) => setTitle(e.target.value)} required autoFocus />}
      </Field>
      <div className="flex flex-col gap-1.5">
        <span className="text-sm font-medium">Text</span>
        <MarkdownEditor label="Text" value={body} onChange={setBody} people={activePeople(members.data)} rows={16} />
      </div>
      {save.error && !Object.keys(errors).length ? <Alert tone="danger">{errorText(save.error)}</Alert> : null}
      <div className="flex gap-2">
        <Button type="submit" disabled={save.isPending || !title.trim()}>
          {save.isPending ? "Saving…" : "Save page"}
        </Button>
        <Button variant="ghost" onClick={onCancel}>
          Cancel
        </Button>
      </div>
    </form>
  );
}
