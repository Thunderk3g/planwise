"use client";

import { useQuery } from "@tanstack/react-query";
import { BugOffIcon } from "lucide-react";
import { useState } from "react";

import { FilterBar } from "@/components/filter-bar";
import { SwitchField } from "@/components/form";
import { IssueList, NoIssues, type SortKey } from "@/components/issue/issue-list";
import { EmptyState, StatStrip } from "@/components/page";
import { useProject } from "@/components/project/context";
import { Button } from "@/components/ui/button";
import { Skeleton } from "@/components/ui/skeleton";
import { apiGet } from "@/lib/api";
import { CAPS, cappedCount } from "@/lib/caps";
import type { IssuePage } from "@/lib/types";

/** Every bug in the project: the items whose type is Bug. */
export default function BugsPage() {
  const { project } = useProject();
  const [sort, setSort] = useState<SortKey>("priority");
  const [openOnly, setOpenOnly] = useState(true);
  const base = `/projects/${project.key}/issues`;
  const count = (extra: string) => apiGet<IssuePage>(`${base}?type=bug&limit=${CAPS.issues}${extra}`).then((page) => page.items.length);
  const open = useQuery({ queryKey: ["issues", project.key, "bugs", "open"], queryFn: () => count("&open_only=true") });
  const all = useQuery({ queryKey: ["issues", project.key, "bugs", "all"], queryFn: () => count("") });
  const urgent = useQuery({ queryKey: ["issues", project.key, "bugs", "urgent"], queryFn: () => count("&open_only=true&priority=1&priority=2") });
  const params = new URLSearchParams({ type: "bug", sort, limit: "50" });
  if (openOnly) params.set("open_only", "true");
  const figure = (value: string | undefined) => (value === undefined ? <Skeleton className="my-1 h-6 w-10" /> : value);
  const tiles = [
    // Counted from lists the server cuts at CAPS.issues: say "200+" instead of a wrong number.
    { label: "Open bugs", value: figure(cappedCount(open.data, CAPS.issues)) },
    { label: "High priority and open", value: figure(cappedCount(urgent.data, CAPS.issues)) },
    {
      label: "Fixed",
      value: figure(all.data === undefined || open.data === undefined ? undefined : `${all.data - open.data}${all.data >= CAPS.issues ? "+" : ""}`),
    },
  ];
  return (
    <div className="flex min-w-0 flex-col gap-4">
      <StatStrip stats={tiles} />
      <FilterBar label="Filter bugs" className="mb-0 justify-between">
        <p className="text-sm text-muted-foreground">To report a bug, use the Create button at the top and choose the type Bug.</p>
        <SwitchField label="Only open bugs" checked={openOnly} onCheckedChange={setOpenOnly} className="items-center" />
      </FilterBar>
      <IssueList
        path={base}
        params={params}
        sort={sort}
        onSort={setSort}
        caption={`Bugs in ${project.name}, with their status, assignee, priority and due date`}
        empty={
          openOnly ? (
            <EmptyState
              icon={<BugOffIcon />}
              title="No open bugs"
              action={
                <Button variant="outline" onClick={() => setOpenOnly(false)}>
                  Show fixed bugs too
                </Button>
              }
            >
              Every bug reported in this project is fixed, or none has been reported yet.
            </EmptyState>
          ) : (
            <NoIssues filtered={false}>No bugs have been reported in this project. To report one, use the Create button at the top and choose the type Bug.</NoIssues>
          )
        }
      />
    </div>
  );
}
