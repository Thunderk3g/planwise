"use client";

import { useInfiniteQuery } from "@tanstack/react-query";
import { ListTodoIcon, SearchXIcon, XIcon } from "lucide-react";
import type { ReactNode } from "react";

import { ListMore, SortableHead, TableCard } from "@/components/data-table";
import { DueDate, IssueLink, LabelChip, Person, PriorityIcon, PriorityLabel, RepeatIcon, StatusBadge, TypeIcon } from "@/components/issue/bits";
import { EmptyState, ErrorState, TableSkeleton } from "@/components/page";
import { Button } from "@/components/ui/button";
import { Table, TableBody, TableCaption, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table";
import { apiGet } from "@/lib/api";
import { formatDateTime, relativeTime } from "@/lib/format";
import type { Issue, IssuePage } from "@/lib/types";
import { cn } from "@/lib/utils";

export type SortKey = "updated" | "created" | "key" | "priority" | "due" | "title" | "status";

// A phone keeps the title and the status; the title cell then carries the key, the
// priority, the assignee and the due date as extra lines (see the row below).
const COLUMNS: { key: SortKey | null; label: string; className?: string }[] = [
  { key: "key", label: "Key", className: "hidden w-28 md:table-cell" },
  { key: "title", label: "Title" },
  { key: "status", label: "Status" },
  { key: null, label: "Assignee", className: "hidden lg:table-cell" },
  { key: "priority", label: "Priority", className: "hidden md:table-cell" },
  { key: "due", label: "Due", className: "hidden sm:table-cell" },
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
  caption = "Items, with their status, assignee, priority and due date",
}: {
  path: string;
  params: URLSearchParams;
  sort?: SortKey;
  onSort?: (sort: SortKey) => void;
  showProject?: boolean;
  empty: ReactNode;
  /** Shown above the results, given the first page (for example a "Go to MKT-42" link). */
  header?: (first: IssuePage & { jump?: string | null }) => ReactNode;
  /** What the table lists, for screen readers. Not shown. */
  caption?: string;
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

  if (query.isPending) return <TableSkeleton rows={6} columns={5} />;
  if (query.error) return <ErrorState error={query.error} onRetry={() => void query.refetch()} />;
  const issues = query.data.pages.flatMap((p) => p.items);
  const top = header ? header(query.data.pages[0]) : null;
  if (!issues.length) return <div className="flex flex-col gap-3">{top}{empty}</div>;

  return (
    <div className="flex min-w-0 flex-col gap-3">
      {top}
      <TableCard>
        <Table>
          <TableCaption className="sr-only">{caption}</TableCaption>
          <TableHeader className="bg-muted/50">
            <TableRow className="hover:bg-transparent">
              {COLUMNS.map((column) => {
                const classes = cn("px-3", column.className);
                // The server sorts each column one way: newest first for Updated and Key, A to Z or soonest first for the rest.
                return column.key && onSort ? (
                  <SortableHead
                    key={column.label}
                    className={classes}
                    direction={column.key === sort ? (column.key === "updated" || column.key === "key" ? "desc" : "asc") : null}
                    onSort={() => onSort(column.key!)}
                  >
                    {column.label}
                  </SortableHead>
                ) : (
                  <TableHead key={column.label} className={classes}>
                    {column.label}
                  </TableHead>
                );
              })}
            </TableRow>
          </TableHeader>
          <TableBody>
            {issues.map((issue) => (
              <TableRow key={issue.id}>
                <TableCell className="hidden px-3 py-2.5 font-mono text-xs text-muted-foreground md:table-cell">
                  <span className="flex items-center gap-1.5">
                    <TypeIcon type={issue.type} />
                    <IssueLink issueKey={issue.key} />
                    <RepeatIcon recurrence={issue.recurrence} />
                  </span>
                </TableCell>
                <th scope="row" className="px-3 py-2.5 text-left align-middle font-normal whitespace-normal">
                  <span className="mb-0.5 flex items-center gap-1.5 font-mono text-xs text-muted-foreground md:hidden">
                    <TypeIcon type={issue.type} />
                    {issue.key}
                    <RepeatIcon recurrence={issue.recurrence} />
                  </span>
                  <IssueLink issueKey={issue.key} className="font-medium break-words">
                    {issue.title}
                  </IssueLink>
                  <IssueMeta issue={issue} showProject={showProject} />
                  <span className="mt-1.5 flex flex-wrap items-center gap-x-3 gap-y-1 text-sm lg:hidden">
                    <span className="md:hidden">
                      <PriorityIcon priority={issue.priority} />
                    </span>
                    <Person person={issue.assignee} />
                    <span className="sm:hidden">
                      <DueDate due={issue.due_date} category={issue.status.category} />
                    </span>
                  </span>
                </th>
                <TableCell className="px-3 py-2.5">
                  <StatusBadge status={issue.status} />
                </TableCell>
                <TableCell className="hidden px-3 py-2.5 lg:table-cell">
                  <Person person={issue.assignee} />
                </TableCell>
                <TableCell className="hidden px-3 py-2.5 md:table-cell">
                  <PriorityLabel priority={issue.priority} />
                </TableCell>
                <TableCell className="hidden px-3 py-2.5 sm:table-cell">
                  {issue.due_date ? <DueDate due={issue.due_date} category={issue.status.category} /> : <span className="text-muted-foreground">No date</span>}
                </TableCell>
                <TableCell className="hidden px-3 py-2.5 text-muted-foreground xl:table-cell">
                  <time dateTime={issue.updated_at} title={formatDateTime(issue.updated_at)}>
                    {relativeTime(issue.updated_at)}
                  </time>
                </TableCell>
              </TableRow>
            ))}
          </TableBody>
        </Table>
        {query.hasNextPage ? (
          <ListMore
            className="border-t px-3 py-2"
            shown={issues.length}
            noun="items"
            loading={query.isFetchingNextPage}
            onMore={() => void query.fetchNextPage()}
          />
        ) : null}
      </TableCard>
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

/**
 * What a list of items shows when it has none. With filters on, it says so and offers the
 * way back (`onClear`); without, `children` says what would be here and how to add it.
 */
export function NoIssues({ filtered, children, onClear }: { filtered: boolean; children?: ReactNode; onClear?: () => void }) {
  return (
    <EmptyState
      icon={filtered ? <SearchXIcon /> : <ListTodoIcon />}
      title={filtered ? "Nothing matches these filters" : "Nothing here yet"}
      action={
        filtered && onClear ? (
          <Button variant="outline" size="sm" onClick={onClear}>
            <XIcon aria-hidden />
            Clear filters
          </Button>
        ) : null
      }
    >
      {filtered ? "Remove a filter to see more." : children ?? "Use the Create button at the top to add the first item."}
    </EmptyState>
  );
}
