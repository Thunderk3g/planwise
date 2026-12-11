"use client";

import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { BookmarkIcon, BookmarkPlusIcon, ChevronDownIcon, SearchIcon, SearchXIcon, Settings2Icon, Trash2Icon, XIcon } from "lucide-react";
import Link from "next/link";
import { useEffect, useRef, useState } from "react";

import { useConfirm } from "@/components/confirm-dialog";
import { Field, FormActions } from "@/components/form";
import { FilterDate, FilterNativeSelect } from "@/components/filter-bar";
import { IssueFilters, filterParams, useUrlFilters } from "@/components/issue/filters";
import { IssueList, type SortKey } from "@/components/issue/issue-list";
import { Modal } from "@/components/modal";
import { EmptyState, PageHeader } from "@/components/page";
import { activePeople, useLabels, useMembers, useStatuses } from "@/components/project/data";
import { Alert } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { DropdownMenu, DropdownMenuContent, DropdownMenuItem, DropdownMenuLabel, DropdownMenuSeparator, DropdownMenuTrigger } from "@/components/ui/dropdown-menu";
import { Input } from "@/components/ui/input";
import { apiDelete, apiGet, apiPost, errorText, fieldErrors } from "@/lib/api";
import { notify } from "@/lib/notify";
import type { Project, SavedFilter } from "@/lib/types";

const KEYS = ["q", "project", "status", "assignee", "label", "type", "priority", "open_only", "due_from", "due_to", "sort"];

export default function SearchPage() {
  const { values, set, active } = useUrlFilters(KEYS);
  const projects = useQuery({ queryKey: ["projects", { archived: true }], queryFn: () => apiGet<Project[]>("/projects?include_archived=true") });
  const projectKey = values.project;
  const statuses = useStatuses(projectKey, !!projectKey);
  const labels = useLabels(projectKey, !!projectKey);
  const members = useMembers(projectKey, !!projectKey);
  const sort = (values.sort || "updated") as SortKey;
  const params = filterParams(values, { sort: "updated", limit: "50" });
  // Any filter besides the words typed: decides what the "nothing found" message suggests.
  const filtered = KEYS.some((k) => k !== "sort" && k !== "q" && values[k]);

  return (
    <>
      <PageHeader title="Search" description="Searches keys, titles and descriptions (not comments)." actions={<SavedFilters values={values} set={set} />} />
      <SearchBox value={values.q} onChange={(q) => set({ q })} />
      <IssueFilters
        values={values}
        set={set}
        active={active}
        statuses={projectKey ? statuses.data : undefined}
        labels={projectKey ? labels.data : undefined}
        people={projectKey ? activePeople(members.data) : undefined}
        extra={
          <>
            <FilterNativeSelect label="Project" value={values.project} onChange={(v) => set({ project: v, status: null, label: null, assignee: values.assignee === "me" || values.assignee === "none" ? values.assignee : null })}>
              <option value="">All my projects</option>
              {(projects.data ?? []).map((p) => (
                <option key={p.id} value={p.key}>
                  {p.name}
                </option>
              ))}
            </FilterNativeSelect>
          </>
        }
        after={
          <>
            <FilterDate label="Due from" value={values.due_from} onChange={(due_from) => set({ due_from })} />
            <FilterDate label="Due to" value={values.due_to} onChange={(due_to) => set({ due_to })} />
          </>
        }
      />
      {values.q || active ? (
        <IssueList
          path="/search"
          params={params}
          sort={values.q ? undefined : sort}
          onSort={values.q ? undefined : (next) => set({ sort: next })}
          showProject
          caption="Items found, with their project, status, assignee, priority and due date"
          empty={
            <EmptyState
              icon={<SearchXIcon />}
              title="Nothing found"
              action={
                filtered ? (
                  <Button variant="outline" size="sm" onClick={() => set(Object.fromEntries(KEYS.filter((k) => k !== "sort" && k !== "q").map((k) => [k, null])))}>
                    <XIcon aria-hidden />
                    Clear filters
                  </Button>
                ) : null
              }
            >
              {filtered ? "Try other words, or remove a filter." : "Try other words, or fewer of them. Search looks at keys, titles and descriptions."}
            </EmptyState>
          }
          header={(first) =>
            first.jump ? (
              <Alert variant="info">
                <Link href={`/i/${first.jump}`} className="font-medium underline underline-offset-2">
                  Open {first.jump}
                </Link>
              </Alert>
            ) : values.q && first.items.length >= 50 ? (
              <p className="text-sm text-muted-foreground">Showing the 50 best matches. Add words or filters to narrow it down.</p>
            ) : null
          }
        />
      ) : (
        <EmptyState icon={<SearchIcon />} title="Search every project you are in">
          Type words or an item key (the code on each card, such as MKT-12), or choose filters.
        </EmptyState>
      )}
    </>
  );
}

/** Waits until the person pauses typing, and until an input method finishes composing. */
function SearchBox({ value, onChange }: { value: string; onChange: (value: string) => void }) {
  const [text, setText] = useState(value);
  const composing = useRef(false);
  const timer = useRef<number | undefined>(undefined);
  const last = useRef(value);
  useEffect(() => {
    if (value !== last.current) {
      last.current = value;
      // Follow the URL when it changes from outside (saved filter, back button).
      setText(value);
    }
  }, [value]);
  // A search still waiting when the person leaves must not pull them back to this page.
  useEffect(() => () => window.clearTimeout(timer.current), []);
  const schedule = (next: string) => {
    window.clearTimeout(timer.current);
    timer.current = window.setTimeout(() => {
      if (!composing.current) {
        last.current = next;
        onChange(next);
      }
    }, 350);
  };
  return (
    <div className="relative mb-3">
      <label htmlFor="search-input" className="sr-only">
        Search
      </label>
      <SearchIcon aria-hidden className="pointer-events-none absolute top-1/2 left-3.5 size-5 -translate-y-1/2 text-muted-foreground" />
      <Input
        id="search-input"
        type="search"
        placeholder="Search, or type an item key"
        value={text}
        autoFocus
        className="h-12 pl-11 text-base md:text-base"
        onChange={(e) => {
          setText(e.target.value);
          schedule(e.target.value);
        }}
        onCompositionStart={() => {
          composing.current = true;
        }}
        onCompositionEnd={(e) => {
          composing.current = false;
          schedule(e.currentTarget.value);
        }}
      />
    </div>
  );
}

function SavedFilters({ values, set }: { values: Record<string, string>; set: (patch: Record<string, string | null>) => void }) {
  const queryClient = useQueryClient();
  const saved = useQuery({ queryKey: ["saved-filters"], queryFn: () => apiGet<SavedFilter[]>("/saved-filters") });
  const [naming, setNaming] = useState(false);
  const [managing, setManaging] = useState(false);
  const confirm = useConfirm();
  const [name, setName] = useState("");
  const query: Record<string, unknown> = {};
  for (const [key, value] of Object.entries(values)) {
    if (!value) continue;
    if (["status", "label", "type"].includes(key)) query[key] = [value];
    else if (key === "priority") query[key] = [Number(value)];
    else if (key === "open_only") query[key] = value === "true";
    else query[key] = value;
  }
  const create = useMutation({
    mutationFn: () => apiPost<SavedFilter>("/saved-filters", { name, query }),
    onSuccess: () => {
      setNaming(false);
      setName("");
      void queryClient.invalidateQueries({ queryKey: ["saved-filters"] });
      notify.success("Search saved.");
    },
  });
  const remove = useMutation({
    mutationFn: (id: string) => apiDelete(`/saved-filters/${id}`),
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: ["saved-filters"] });
      notify.success("Saved search deleted.");
    },
    onError: (error) => notify.error(error),
  });

  function apply(filter: SavedFilter) {
    const patch: Record<string, string | null> = Object.fromEntries(KEYS.map((k) => [k, null]));
    for (const [key, value] of Object.entries(filter.query)) {
      patch[key] = Array.isArray(value) ? String(value[0] ?? "") : String(value);
    }
    if (patch.open_only === "false") patch.open_only = null;
    set(patch);
  }

  return (
    <>
      {saved.data?.length ? (
        <DropdownMenu>
          <DropdownMenuTrigger asChild>
            <Button variant="outline">
              <BookmarkIcon aria-hidden />
              Saved searches
              <ChevronDownIcon aria-hidden className="text-muted-foreground" />
            </Button>
          </DropdownMenuTrigger>
          <DropdownMenuContent align="end" className="max-w-72">
            <DropdownMenuLabel>Run a saved search</DropdownMenuLabel>
            {saved.data.map((f) => (
              <DropdownMenuItem key={f.id} onSelect={() => apply(f)}>
                <span className="truncate">{f.name}</span>
              </DropdownMenuItem>
            ))}
            <DropdownMenuSeparator />
            <DropdownMenuItem onSelect={() => setManaging(true)}>
              <Settings2Icon aria-hidden />
              Manage saved searches
            </DropdownMenuItem>
          </DropdownMenuContent>
        </DropdownMenu>
      ) : null}
      <Button variant="outline" disabled={!Object.keys(query).length} title={Object.keys(query).length ? undefined : "Type words or choose a filter first"} onClick={() => setNaming(true)}>
        <BookmarkPlusIcon aria-hidden />
        Save this search
      </Button>
      <Modal open={naming} onClose={() => setNaming(false)} title="Save this search" description="Keeps the words and filters you have now, so you can run them again from Saved searches. Only you can see your saved searches." size="sm">
        <form
          className="flex flex-col gap-4"
          onSubmit={(e) => {
            e.preventDefault();
            create.mutate();
          }}
        >
          <Field label="Name" hint="For example: My open bugs" error={fieldErrors(create.error).name}>
            {(props) => <Input {...props} value={name} onChange={(e) => setName(e.target.value)} required autoFocus />}
          </Field>
          {create.error && !fieldErrors(create.error).name ? <Alert variant="destructive">{errorText(create.error)}</Alert> : null}
          <FormActions>
            <Button variant="ghost" onClick={() => setNaming(false)}>
              Cancel
            </Button>
            <Button type="submit" disabled={create.isPending}>
              {create.isPending ? "Saving…" : "Save search"}
            </Button>
          </FormActions>
        </form>
      </Modal>
      <Modal open={managing} onClose={() => setManaging(false)} title="Saved searches" description="Only you can see these. Deleting one does not delete any item." size="sm">
        {saved.data?.length ? (
          <ul className="flex flex-col divide-y rounded-lg border">
            {saved.data.map((f) => (
              <li key={f.id} className="flex items-center justify-between gap-2 py-1 pr-1 pl-3 text-sm">
                <span className="min-w-0 truncate">{f.name}</span>
                <Button
                  size="icon-sm"
                  variant="ghost"
                  className="text-destructive hover:text-destructive"
                  aria-label={`Delete the saved search ${f.name}`}
                  title="Delete"
                  disabled={remove.isPending}
                  onClick={async () => {
                    if (await confirm({ title: `Delete the saved search “${f.name}”?`, description: "The items it finds stay as they are. This cannot be undone.", confirmLabel: "Delete", destructive: true })) remove.mutate(f.id);
                  }}
                >
                  <Trash2Icon aria-hidden />
                </Button>
              </li>
            ))}
          </ul>
        ) : (
          <p className="text-sm text-muted-foreground">You have no saved searches left.</p>
        )}
        <FormActions>
          <Button variant="outline" onClick={() => setManaging(false)}>
            Done
          </Button>
        </FormActions>
      </Modal>
    </>
  );
}
