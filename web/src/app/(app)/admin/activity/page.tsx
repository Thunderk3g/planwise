"use client";

import { useQuery } from "@tanstack/react-query";
import { DownloadIcon, HistoryIcon } from "lucide-react";
import Link from "next/link";
import { useId, useState } from "react";

import { DataTable } from "@/components/data-table";
import { FilterBar } from "@/components/filter-bar";
import { EmptyState, ErrorState, TableSkeleton } from "@/components/page";
import { PageIntro } from "@/components/page-intro";
import { Alert } from "@/components/ui/alert";
import { Badge, type BadgeVariant } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { NativeSelect } from "@/components/ui/native-select";
import { apiGet } from "@/lib/api";
import { addDays, formatDateTime, todayIso } from "@/lib/format";
import type { Project } from "@/lib/types";

type Entry = {
  id: string;
  at: string;
  actor: { id: string; display_name: string } | null;
  project: { key: string; name: string } | null;
  item: { key: string; title: string } | null;
  area: string;
  what: string;
};
type ActivityLog = { entries: Entry[]; more: boolean; limit: number };
type Filters = { user: string; project: string; start: string; end: string };

// The kind of change, as a word in front of what happened. Status moves, time and admin
// actions stand out from the everyday ones (Task, Comment, File).
const AREA_TONE: Record<string, BadgeVariant> = {
  Status: "in_progress",
  Time: "warning",
  Admin: "outline",
};

/** A date in the filter row, with its word in front ("From", "To"). */
function DateFilter({ label, value, onChange }: { label: string; value: string; onChange: (value: string) => void }) {
  const id = useId();
  return (
    <div className="flex min-w-0 flex-1 items-center gap-1.5 sm:flex-none">
      <Label htmlFor={id} className="font-normal text-muted-foreground">
        {label}
      </Label>
      <Input id={id} type="date" className="h-8 min-w-0 px-2 sm:w-auto sm:px-3" value={value} onChange={(e) => onChange(e.target.value)} />
    </div>
  );
}

/** F-02: who did what, newest first, for global admins. */
export default function ActivityPage() {
  const [filters, setFilters] = useState<Filters>({ user: "", project: "", start: addDays(todayIso(), -30), end: "" });
  const query = new URLSearchParams(Object.entries(filters).filter(([, value]) => value)).toString();
  const log = useQuery({
    queryKey: ["admin", "activity", query],
    queryFn: () => apiGet<ActivityLog>(`/admin/activity${query ? `?${query}` : ""}`),
  });
  // Everyone, deactivated people included: their past actions are still in the log.
  const people = useQuery({
    queryKey: ["admin", "users"],
    queryFn: () => apiGet<{ users: { id: string; display_name: string; is_active: boolean }[] }>("/admin/users"),
  });
  const projects = useQuery({ queryKey: ["projects", { archived: false }], queryFn: () => apiGet<Project[]>("/projects") });
  const set = (change: Partial<Filters>) => setFilters((current) => ({ ...current, ...change }));
  const suffix = query ? `?${query}` : "";
  const clear = () => setFilters({ user: "", project: "", start: "", end: "" });

  return (
    <div className="flex min-w-0 flex-col gap-4">
      <PageIntro
        actions={
          <>
            <Button variant="outline" size="sm" asChild>
              <a href={`/api/v1/admin/activity.csv${suffix}`} download>
                <DownloadIcon aria-hidden />
                Download CSV
              </a>
            </Button>
            <Button variant="outline" size="sm" asChild>
              <a href={`/api/v1/admin/activity.xlsx${suffix}`} download>
                <DownloadIcon aria-hidden />
                Download Excel
              </a>
            </Button>
          </>
        }
      >
        Who did what, newest first: task changes, status moves, comments, files, time entries and admin actions. The
        downloads use the same filters.
      </PageIntro>
      <FilterBar label="Filter the activity log" active={Boolean(query)} onClear={clear} className="mb-0">
        <NativeSelect
          size="sm"
          aria-label="Person"
          wrapperClassName="w-full sm:w-52"
          value={filters.user}
          onChange={(e) => set({ user: e.target.value })}
        >
          <option value="">Everyone</option>
          {people.data?.users.map((person) => (
            <option key={person.id} value={person.id}>
              {person.display_name}
              {person.is_active ? "" : " (deactivated)"}
            </option>
          ))}
        </NativeSelect>
        <NativeSelect
          size="sm"
          aria-label="Project"
          wrapperClassName="w-full sm:w-52"
          value={filters.project}
          onChange={(e) => set({ project: e.target.value })}
        >
          <option value="">All projects</option>
          {projects.data?.map((project) => (
            <option key={project.id} value={project.key}>
              {project.name} ({project.key})
            </option>
          ))}
        </NativeSelect>
        <div className="flex w-full min-w-0 items-center gap-3 sm:w-auto">
          <DateFilter label="From" value={filters.start} onChange={(start) => set({ start })} />
          <DateFilter label="To" value={filters.end} onChange={(end) => set({ end })} />
        </div>
      </FilterBar>
      {log.isPending ? (
        <TableSkeleton rows={8} columns={5} />
      ) : log.error ? (
        <ErrorState error={log.error} onRetry={() => void log.refetch()} />
      ) : (
        <>
          {log.data.more ? (
            <Alert variant="info">
              Showing the latest {log.data.limit}. Narrow the filters to see older entries, or download the file for up to 50,000 rows.
            </Alert>
          ) : null}
          <DataTable
            caption="The activity log: when, who, in which project, on which item, and what happened"
            columns={[
              {
                key: "when",
                header: "When",
                hideBelow: "sm",
                className: "text-muted-foreground",
                cell: (entry) => formatDateTime(entry.at),
              },
              {
                key: "who",
                header: "Who",
                hideBelow: "sm",
                className: "font-medium",
                cell: (entry) => entry.actor?.display_name ?? "Planwise",
              },
              {
                key: "project",
                header: "Project",
                hideBelow: "lg",
                className: "whitespace-normal",
                cell: (entry) => entry.project?.name ?? <span className="text-muted-foreground">—</span>,
              },
              {
                key: "item",
                header: "Item",
                hideBelow: "md",
                className: "max-w-xs whitespace-normal",
                cell: (entry) =>
                  entry.item ? (
                    <Link href={`/i/${entry.item.key}`} className="underline-offset-2 hover:underline">
                      <span className="font-mono text-xs text-muted-foreground">{entry.item.key}</span> {entry.item.title}
                    </Link>
                  ) : (
                    <span className="text-muted-foreground">—</span>
                  ),
              },
              {
                key: "what",
                header: "What happened",
                className: "whitespace-normal sm:min-w-64",
                cell: (entry) => (
                  <div className="flex flex-col gap-1">
                    {/* On a phone the other columns are folded into this one. */}
                    <span className="text-xs text-muted-foreground sm:hidden">
                      <span className="font-medium text-foreground">{entry.actor?.display_name ?? "Planwise"}</span> · {formatDateTime(entry.at)}
                    </span>
                    <span>
                      <Badge variant={AREA_TONE[entry.area] ?? "neutral"} className="mr-2 align-middle">
                        {entry.area}
                      </Badge>
                      {entry.what}
                    </span>
                    {entry.item ? (
                      <Link href={`/i/${entry.item.key}`} className="text-muted-foreground underline-offset-2 hover:underline md:hidden">
                        <span className="font-mono text-xs">{entry.item.key}</span> {entry.item.title}
                      </Link>
                    ) : entry.project ? (
                      <span className="text-muted-foreground md:hidden">{entry.project.name}</span>
                    ) : null}
                  </div>
                ),
              },
            ]}
            rows={log.data.entries}
            rowKey={(entry) => entry.id}
            empty={
              <EmptyState
                compact
                icon={<HistoryIcon />}
                title="No activity for these filters"
                action={
                  query ? (
                    <Button variant="outline" onClick={clear}>
                      Clear filters
                    </Button>
                  ) : null
                }
              >
                Choose another person, project or dates, or clear the filters to see everything.
              </EmptyState>
            }
          />
        </>
      )}
    </div>
  );
}
