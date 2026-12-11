"use client";

import { useQuery } from "@tanstack/react-query";
import Link from "next/link";
import { useState } from "react";

import { EmptyState, ErrorState, Loading } from "@/components/page";
import { Button } from "@/components/ui/button";
import { Card, CardContent } from "@/components/ui/card";
import { Input } from "@/components/ui/input";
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

const AREA_STYLE: Record<string, string> = {
  Status: "bg-blue-100 text-blue-800 dark:bg-blue-950 dark:text-blue-200",
  Time: "bg-amber-100 text-amber-800 dark:bg-amber-950 dark:text-amber-200",
  Admin: "bg-purple-100 text-purple-800 dark:bg-purple-950 dark:text-purple-200",
};

const linkButton = "inline-flex h-9 items-center rounded-md bg-muted px-3.5 text-sm font-medium hover:bg-border";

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

  return (
    <div className="flex flex-col gap-4">
      <div className="flex flex-wrap items-end gap-3">
        <label className="flex flex-col gap-1 text-xs font-medium text-muted-foreground">
          Person
          <NativeSelect wrapperClassName="text-foreground" value={filters.user} onChange={(e) => set({ user: e.target.value })}>
            <option value="">Everyone</option>
            {people.data?.users.map((person) => (
              <option key={person.id} value={person.id}>
                {person.display_name}
                {person.is_active ? "" : " (deactivated)"}
              </option>
            ))}
          </NativeSelect>
        </label>
        <label className="flex flex-col gap-1 text-xs font-medium text-muted-foreground">
          Project
          <NativeSelect wrapperClassName="text-foreground" value={filters.project} onChange={(e) => set({ project: e.target.value })}>
            <option value="">All projects</option>
            {projects.data?.map((project) => (
              <option key={project.id} value={project.key}>
                {project.name} ({project.key})
              </option>
            ))}
          </NativeSelect>
        </label>
        <label className="flex flex-col gap-1 text-xs font-medium text-muted-foreground">
          From
          <Input type="date" className="h-9 text-foreground" value={filters.start} onChange={(e) => set({ start: e.target.value })} />
        </label>
        <label className="flex flex-col gap-1 text-xs font-medium text-muted-foreground">
          To
          <Input type="date" className="h-9 text-foreground" value={filters.end} onChange={(e) => set({ end: e.target.value })} />
        </label>
        <Button variant="ghost" size="sm" onClick={() => setFilters({ user: "", project: "", start: "", end: "" })}>
          Clear filters
        </Button>
        <div className="ml-auto flex flex-wrap gap-2">
          <a className={linkButton} href={`/api/v1/admin/activity.csv${suffix}`} download>
            Download CSV
          </a>
          <a className={linkButton} href={`/api/v1/admin/activity.xlsx${suffix}`} download>
            Download Excel
          </a>
        </div>
      </div>
      {log.isPending ? (
        <Loading />
      ) : log.error ? (
        <ErrorState error={log.error} />
      ) : !log.data.entries.length ? (
        <EmptyState title="No activity for these filters" />
      ) : (
        <Card>
          <CardContent className="overflow-x-auto">
            <p className="mb-3 text-sm text-muted-foreground">
              Task changes, status moves, comments, files, time entries and admin actions, newest first.
              {log.data.more
                ? ` Showing the latest ${log.data.limit}: narrow the filters, or download the file for up to 50,000 rows.`
                : ""}
            </p>
            <table className="w-full text-left text-sm">
              <thead className="text-xs text-muted-foreground">
                <tr className="border-b">
                  <th className="py-2 pr-3 font-medium">When</th>
                  <th className="py-2 pr-3 font-medium">Who</th>
                  <th className="py-2 pr-3 font-medium">Project</th>
                  <th className="py-2 pr-3 font-medium">Item</th>
                  <th className="py-2 pr-3 font-medium">What happened</th>
                </tr>
              </thead>
              <tbody className="divide-y">
                {log.data.entries.map((entry) => (
                  <tr key={entry.id} className="align-top">
                    <td className="whitespace-nowrap py-2 pr-3 text-muted-foreground">{formatDateTime(entry.at)}</td>
                    <td className="whitespace-nowrap py-2 pr-3 font-medium">{entry.actor?.display_name ?? "Planwise"}</td>
                    <td className="py-2 pr-3">{entry.project?.name ?? "—"}</td>
                    <td className="py-2 pr-3">
                      {entry.item ? (
                        <Link href={`/i/${entry.item.key}`} className="underline-offset-2 hover:underline">
                          <span className="font-mono text-xs text-muted-foreground">{entry.item.key}</span> {entry.item.title}
                        </Link>
                      ) : (
                        "—"
                      )}
                    </td>
                    <td className="py-2 pr-3">
                      <span
                        className={`mr-2 inline-block rounded px-1.5 py-0.5 text-[11px] font-semibold ${AREA_STYLE[entry.area] ?? "bg-muted text-muted-foreground"}`}
                      >
                        {entry.area}
                      </span>
                      {entry.what}
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </CardContent>
        </Card>
      )}
    </div>
  );
}
