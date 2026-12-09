"use client";

import { useInfiniteQuery } from "@tanstack/react-query";
import type { ReactNode } from "react";

import { DueDate, IssueLink, LabelChip, Person, PriorityIcon, RepeatIcon, StatusBadge, TypeIcon } from "@/components/issue/bits";
import { EmptyState, ErrorState, Loading } from "@/components/page";
import { Button } from "@/components/ui/button";
import { apiGet } from "@/lib/api";
import { relativeTime } from "@/lib/format";
import type { Issue, IssuePage } from "@/lib/types";
import { cn } from "@/lib/utils";

export type SortKey = "updated" | "created" | "key" | "priority" | "due" | "title" | "status";

const COLUMNS: { key: SortKey | null; label: string; className?: string }[] = [
  { key: "key", label: "Key", className: "w-24" },
  { key: "title", label: "Title", className: "min-w-56" },
  { key: "status", label: "Status" },
  { key: null, label: "Assignee" },
  { key: "priority", label: "Priority" },
  { key: "due", label: "Due" },
  { key: "updated", label: "Updated", className: "hidden xl:table-cell" },
];

/** A paged, sortable list of issues from any list endpoint ("/projects/MKT/issues?...", "/search?..."). */
export function IssueList({
  path,
  params,
  sort,
  onSort,
  showProject = false,
  empty,
  header,
}: {
  path: string;
  params: URLSearchParams;
  sort?: SortKey;
  onSort?: (sort: SortKey) => void;
  showProject?: boolean;
  empty: ReactNode;
  /** Shown above the results, given the first page (for example a "Go to MKT-42" link). */
  header?: (first: IssuePage & { jump?: string | null }) => ReactNode;
}) {
  const query = useInfiniteQuery({
    queryKey: ["issues", path, params.toString()],
    queryFn: ({ pageParam }) => {
      const next = new URLSearchParams(params);
      if (pageParam) next.set("cursor", pageParam);
      return apiGet<IssuePage>(`${path}?${next.toString()}`);
    },
    initialPageParam: "",
    getNextPageParam: (last) => last.next_cursor ?? undefined,
  });

  if (query.isPending) return <Loading />;
  if (query.error) return <ErrorState error={query.error} />;
  const issues = query.data.pages.flatMap((p) => p.items);
  const top = header ? header(query.data.pages[0]) : null;
  if (!issues.length) return <>{top}{empty}</>;

  return (
    <div className="flex flex-col gap-3">
      {top}
      <div className="hidden overflow-x-auto rounded-lg border xl:block">
        <table className="w-full text-left text-sm">
          <thead className="bg-muted/50 text-muted-foreground">
            <tr>
              {COLUMNS.map((column) => (
                <th key={column.label} scope="col" className={cn("whitespace-nowrap px-3 py-2 font-medium", column.className)} aria-sort={column.key && column.key === sort ? (column.key === "updated" || column.key === "key" ? "descending" : "ascending") : undefined}>
                  {column.key && onSort ? (
                    <button type="button" className={cn("hover:text-foreground", column.key === sort && "font-semibold text-foreground")} onClick={() => onSort(column.key!)}>
                      {column.label}
                      {column.key === sort ? " ▾" : ""}
                    </button>
                  ) : (
                    column.label
                  )}
                </th>
              ))}
            </tr>
          </thead>
          <tbody>
            {issues.map((issue) => (
              <tr key={issue.id} className="border-t hover:bg-accent/50">
                <td className="px-3 py-2 font-mono text-muted-foreground whitespace-nowrap">
                  <TypeIcon type={issue.type} /> <IssueLink issueKey={issue.key} /> <RepeatIcon recurrence={issue.recurrence} className="align-middle" />
                </td>
                <td className="px-3 py-2">
                  <IssueLink issueKey={issue.key} className="font-medium">
                    {issue.title}
                  </IssueLink>
                  <IssueMeta issue={issue} showProject={showProject} />
                </td>
                <td className="whitespace-nowrap px-3 py-2">
                  <StatusBadge status={issue.status} />
                </td>
                <td className="whitespace-nowrap px-3 py-2">
                  <Person person={issue.assignee} />
                </td>
                <td className="px-3 py-2">
                  <PriorityIcon priority={issue.priority} />
                </td>
                <td className="whitespace-nowrap px-3 py-2">
                  <DueDate due={issue.due_date} category={issue.status.category} />
                </td>
                <td className="hidden whitespace-nowrap px-3 py-2 text-muted-foreground xl:table-cell">{relativeTime(issue.updated_at)}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
      <ul className="grid gap-2 sm:grid-cols-2 xl:hidden">
        {issues.map((issue) => (
          <li key={issue.id} className="rounded-lg border bg-card p-3">
            <div className="flex items-center justify-between gap-2 text-sm">
              <span className="font-mono text-muted-foreground">
                <TypeIcon type={issue.type} /> {issue.key} <RepeatIcon recurrence={issue.recurrence} className="align-middle" />
              </span>
              <StatusBadge status={issue.status} />
            </div>
            <IssueLink issueKey={issue.key} className="mt-1 block font-medium">
              {issue.title}
            </IssueLink>
            <IssueMeta issue={issue} showProject={showProject} />
            <div className="mt-2 flex flex-wrap items-center gap-3 text-sm">
              <PriorityIcon priority={issue.priority} />
              <Person person={issue.assignee} />
              <DueDate due={issue.due_date} category={issue.status.category} />
            </div>
          </li>
        ))}
      </ul>
      {query.hasNextPage ? (
        <Button variant="outline" className="self-center" disabled={query.isFetchingNextPage} onClick={() => void query.fetchNextPage()}>
          {query.isFetchingNextPage ? "Loading…" : "Load more"}
        </Button>
      ) : null}
    </div>
  );
}

function IssueMeta({ issue, showProject }: { issue: Issue; showProject: boolean }) {
  if (!showProject && !issue.labels.length && !issue.parent) return null;
  return (
    <div className="mt-1 flex flex-wrap items-center gap-1 text-xs text-muted-foreground">
      {showProject ? <span>{issue.project.name}</span> : null}
      {issue.parent ? <span>in {issue.parent.key}</span> : null}
      {issue.labels.map((label) => (
        <LabelChip key={label.id} label={label} />
      ))}
    </div>
  );
}

export function NoIssues({ filtered, children }: { filtered: boolean; children?: ReactNode }) {
  return (
    <EmptyState title={filtered ? "Nothing matches these filters" : "Nothing here yet"}>
      {filtered ? "Try removing a filter." : children ?? "Use the Create button to add the first item."}
    </EmptyState>
  );
}
