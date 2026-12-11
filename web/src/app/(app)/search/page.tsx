"use client";

import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import Link from "next/link";
import { useEffect, useRef, useState } from "react";

import { FilterSelect, IssueFilters, filterParams, useUrlFilters } from "@/components/issue/filters";
import { IssueList, NoIssues, type SortKey } from "@/components/issue/issue-list";
import { PageHeader } from "@/components/page";
import { activePeople, useLabels, useMembers, useStatuses } from "@/components/project/data";
import { Alert } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { Dialog } from "@/components/ui/dialog";
import { Field, Input } from "@/components/ui/input";
import { apiDelete, apiGet, apiPost, errorText } from "@/lib/api";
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
            <FilterSelect label="Project" value={values.project} onChange={(v) => set({ project: v, status: null, label: null, assignee: values.assignee === "me" || values.assignee === "none" ? values.assignee : null })}>
              <option value="">All my projects</option>
              {(projects.data ?? []).map((p) => (
                <option key={p.id} value={p.key}>
                  {p.name}
                </option>
              ))}
            </FilterSelect>
            <label className="flex flex-col gap-1 text-xs font-medium text-muted-foreground">
              Due from
              <Input type="date" className="h-9" value={values.due_from} onChange={(e) => set({ due_from: e.target.value })} />
            </label>
            <label className="flex flex-col gap-1 text-xs font-medium text-muted-foreground">
              Due to
              <Input type="date" className="h-9" value={values.due_to} onChange={(e) => set({ due_to: e.target.value })} />
            </label>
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
          empty={<NoIssues filtered>Nothing found.</NoIssues>}
          header={(first) =>
            first.jump ? (
              <Alert tone="info">
                <Link href={`/i/${first.jump}`} className="font-medium underline">
                  Open {first.jump}
                </Link>
              </Alert>
            ) : values.q && first.items.length >= 50 ? (
              <p className="text-sm text-muted-foreground">Showing the 50 best matches. Add words or filters to narrow it down.</p>
            ) : null
          }
        />
      ) : (
        <p className="text-muted-foreground">Type words, or an item key (the code on each card, such as the project key and a number), or choose filters.</p>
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
    <div className="mb-4">
      <label htmlFor="search-input" className="sr-only">
        Search
      </label>
      <Input
        id="search-input"
        type="search"
        placeholder="Search, or type an item key"
        value={text}
        autoFocus
        className="h-12 text-base"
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
    },
  });
  const remove = useMutation({
    mutationFn: (id: string) => apiDelete(`/saved-filters/${id}`),
    onSuccess: () => void queryClient.invalidateQueries({ queryKey: ["saved-filters"] }),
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
        <FilterSelect
          label="Saved filters"
          value=""
          onChange={(id) => {
            const filter = saved.data?.find((f) => f.id === id);
            if (filter) apply(filter);
          }}
        >
          <option value="">Choose…</option>
          {saved.data.map((f) => (
            <option key={f.id} value={f.id}>
              {f.name}
            </option>
          ))}
        </FilterSelect>
      ) : null}
      <Button variant="outline" className="self-end" disabled={!Object.keys(query).length} onClick={() => setNaming(true)}>
        Save this search
      </Button>
      <Dialog open={naming} onClose={() => setNaming(false)} title="Save this search" description="Saved searches are private to you.">
        <form
          className="flex flex-col gap-3"
          onSubmit={(e) => {
            e.preventDefault();
            create.mutate();
          }}
        >
          <Field label="Name">{(props) => <Input {...props} value={name} onChange={(e) => setName(e.target.value)} required autoFocus />}</Field>
          {create.error ? <Alert tone="danger">{errorText(create.error)}</Alert> : null}
          {saved.data?.length ? (
            <div className="flex flex-col gap-1 text-sm">
              <span className="font-medium">Your saved searches</span>
              {saved.data.map((f) => (
                <span key={f.id} className="flex items-center justify-between">
                  {f.name}
                  <Button size="sm" variant="ghost" onClick={() => remove.mutate(f.id)}>
                    Delete
                  </Button>
                </span>
              ))}
            </div>
          ) : null}
          <div className="flex justify-end gap-2">
            <Button variant="ghost" onClick={() => setNaming(false)}>
              Cancel
            </Button>
            <Button type="submit" disabled={create.isPending}>
              Save
            </Button>
          </div>
        </form>
      </Dialog>
    </>
  );
}
