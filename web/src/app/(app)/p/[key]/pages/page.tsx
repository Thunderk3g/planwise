"use client";

/** Project pages: short articles written in Markdown (plans, meeting notes, checklists). */
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { FileTextIcon, PencilIcon, PlusIcon, Trash2Icon } from "lucide-react";
import Link from "next/link";
import { useRouter, useSearchParams } from "next/navigation";
import { useRef, useState } from "react";

import { useConfirm } from "@/components/confirm-dialog";
import { Field, FormActions } from "@/components/form";
import { Markdown } from "@/components/issue/bits";
import { MarkdownEditor } from "@/components/markdown-editor";
import { CardSkeleton, EmptyState, ErrorState, ListSkeleton } from "@/components/page";
import { useProject } from "@/components/project/context";
import { activePeople, useMembers } from "@/components/project/data";
import { useMe } from "@/components/session";
import { Alert } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { NativeSelect } from "@/components/ui/native-select";
import { ApiError, apiDelete, apiGet, apiPatch, apiPost, errorText, fieldErrors } from "@/lib/api";
import { useDraft } from "@/lib/drafts";
import { formatDate } from "@/lib/format";
import { notify } from "@/lib/notify";
import type { WikiPage } from "@/lib/types";
import { cn } from "@/lib/utils";

export default function PagesPage() {
  const { project, canWrite, isAdmin } = useProject();
  const router = useRouter();
  const params = useSearchParams();
  const queryClient = useQueryClient();
  const confirm = useConfirm();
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
      notify.success("Page deleted.");
    },
  });

  if (pages.isPending) {
    return (
      <div className="grid gap-4 md:grid-cols-[16rem_minmax(0,1fr)] md:gap-6">
        <ListSkeleton rows={4} />
        <CardSkeleton lines={6} />
      </div>
    );
  }
  if (pages.error) return <ErrorState error={pages.error} onRetry={() => void pages.refetch()} />;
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
      <EmptyState
        icon={<FileTextIcon />}
        title="No pages yet"
        action={
          canWrite ? (
            <Button onClick={() => setMode("new")}>
              <PlusIcon aria-hidden />
              Write the first page
            </Button>
          ) : null
        }
      >
        Pages hold what the team needs to read more than once: the plan, meeting notes, a checklist.
        {canWrite ? "" : " A member of this project can write the first one."}
      </EmptyState>
    );
  }
  return (
    <div className="grid gap-4 md:grid-cols-[16rem_minmax(0,1fr)] md:gap-6">
      <div className="flex min-w-0 flex-col gap-3">
        {canWrite ? (
          <Button onClick={() => setMode("new")}>
            <PlusIcon aria-hidden />
            New page
          </Button>
        ) : null}
        {/* On a phone the list of pages is the phone's own picker, so the page itself stays near the top. */}
        <NativeSelect aria-label="Page" wrapperClassName="md:hidden" value={selected ?? ""} onChange={(e) => open(e.target.value)}>
          {pages.data.map((item) => (
            <option key={item.id} value={item.id}>
              {item.title}
            </option>
          ))}
        </NativeSelect>
        <nav aria-label="Pages" className="hidden flex-col gap-0.5 rounded-lg border bg-card p-1.5 shadow-xs md:flex">
          {pages.data.map((item) => (
            <Link
              key={item.id}
              href={`/p/${project.key}/pages?page=${item.id}`}
              aria-current={item.id === selected ? "page" : undefined}
              onClick={() => setMode("read")}
              className={cn(
                "rounded-md px-2.5 py-2 text-sm break-words outline-none hover:bg-accent focus-visible:ring-[3px] focus-visible:ring-ring/50",
                item.id === selected && "bg-selected font-medium text-selected-foreground hover:bg-selected",
              )}
            >
              {item.title}
            </Link>
          ))}
        </nav>
      </div>
      <div className="min-w-0">
        {page.isPending ? (
          <CardSkeleton lines={6} />
        ) : page.error ? (
          <ErrorState error={page.error} what="this page" onRetry={() => void page.refetch()} />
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
          <article className="flex min-w-0 flex-col gap-4 rounded-lg border bg-card p-4 shadow-xs sm:p-6">
            <header className="flex flex-wrap items-start justify-between gap-x-4 gap-y-3 border-b pb-4">
              <div className="flex min-w-0 flex-col gap-1">
                <h2 className="text-xl leading-tight font-bold tracking-tight break-words sm:text-2xl">{page.data.title}</h2>
                <p className="text-sm text-muted-foreground">
                  Last changed by {page.data.updated_by?.display_name ?? "someone"} on {formatDate(page.data.updated_at)}
                </p>
              </div>
              <div className="flex gap-2">
                {canWrite ? (
                  <Button variant="outline" size="sm" onClick={() => setMode("edit")}>
                    <PencilIcon aria-hidden />
                    Edit
                  </Button>
                ) : null}
                {isAdmin && !project.is_archived ? (
                  <Button
                    variant="ghost"
                    size="sm"
                    className="text-destructive hover:text-destructive"
                    disabled={remove.isPending}
                    onClick={async () => {
                      const ok = await confirm({
                        title: `Delete the page “${page.data.title}”?`,
                        description: "The page and its text are removed for everyone. This cannot be undone.",
                        confirmLabel: "Delete",
                        destructive: true,
                      });
                      if (ok) remove.mutate(page.data.id);
                    }}
                  >
                    <Trash2Icon aria-hidden />
                    {remove.isPending ? "Deleting…" : "Delete"}
                  </Button>
                ) : null}
              </div>
            </header>
            {remove.error ? <Alert variant="destructive">{errorText(remove.error)}</Alert> : null}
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
  const me = useMe();
  // What is typed is kept as a draft (a reload, an expired session or a slip of the hand
  // would otherwise lose a long text). `base` is the version of the page the text started from.
  const draft = useDraft<{ title: string; body: string; base: string | null } | null>(
    me.user.id,
    page ? `page:${page.id}` : `page:new:${project.key}`,
    null,
  );
  const title = draft.value?.title ?? page?.title ?? "";
  const body = draft.value?.body ?? page?.body_md ?? "";
  const base = draft.value ? draft.value.base : (page?.updated_at ?? null);
  const setTitle = (next: string) => draft.setValue({ title: next, body, base });
  const setBody = (next: string) => draft.setValue({ title, body: next, base });
  // The API takes the last save as it comes. Before saving, look whether someone else saved
  // the page since this text was started; the first time, stop and say so.
  const warned = useRef(false);
  const save = useMutation({
    mutationFn: async () => {
      if (!page) return apiPost<WikiPage>(`/projects/${project.key}/pages`, { title, body_md: body });
      if (!warned.current) {
        const latest = await apiGet<WikiPage>(`/projects/${project.key}/pages/${page.id}`);
        if (base !== null && latest.updated_at !== base) {
          warned.current = true;
          throw new ApiError(
            "conflict",
            `${latest.updated_by?.display_name ?? "Someone"} changed this page after you started. Your text is kept here. ` +
              "Open the page in another tab to see their version, then press Save page again to replace it with yours.",
            409,
            null,
          );
        }
      }
      return apiPatch<WikiPage>(`/projects/${project.key}/pages/${page.id}`, { title, body_md: body });
    },
    onSuccess: (saved) => {
      draft.clear();
      onSaved(saved);
      notify.success(page ? "Page saved." : "Page created.");
    },
  });
  const errors = fieldErrors(save.error);
  return (
    <form
      className="flex max-w-3xl flex-col gap-4 rounded-lg border bg-card p-4 shadow-xs sm:p-6"
      onSubmit={(e) => {
        e.preventDefault();
        save.mutate();
      }}
    >
      <h2 className="text-lg leading-tight font-semibold">{page ? "Edit page" : "New page"}</h2>
      {draft.restored ? <Alert variant="info">Text you had not saved was put back. Cancel discards it.</Alert> : null}
      <Field label="Title" hint={page ? undefined : "For example: Launch plan, or Meeting notes 12 May"} error={errors.title}>
        {(p) => <Input {...p} value={title} maxLength={200} onChange={(e) => setTitle(e.target.value)} required autoFocus />}
      </Field>
      <div className="flex flex-col gap-1.5">
        <span className="text-sm leading-snug font-medium">Text</span>
        <MarkdownEditor label="Text" value={body} onChange={setBody} people={activePeople(members.data)} rows={16} />
        {errors.body_md ? (
          <p role="alert" className="text-sm text-destructive">
            {errors.body_md}
          </p>
        ) : null}
      </div>
      {save.error && !Object.keys(errors).length ? <Alert variant="destructive">{errorText(save.error)}</Alert> : null}
      <FormActions>
        <Button
          variant="ghost"
          onClick={() => {
            draft.clear();
            onCancel();
          }}
        >
          Cancel
        </Button>
        <Button type="submit" disabled={save.isPending || !title.trim()}>
          {save.isPending ? "Saving…" : "Save page"}
        </Button>
      </FormActions>
    </form>
  );
}
