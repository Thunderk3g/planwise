"use client";

import { useQuery } from "@tanstack/react-query";
import { useState } from "react";

import { IssueList, NoIssues, type SortKey } from "@/components/issue/issue-list";
import { useProject } from "@/components/project/context";
import { Card, CardContent } from "@/components/ui/card";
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
  const tiles = [
    // Counted from lists the server cuts at CAPS.issues: say "200+" instead of a wrong number.
    { label: "Open bugs", value: cappedCount(open.data, CAPS.issues) },
    { label: "High priority and open", value: cappedCount(urgent.data, CAPS.issues) },
    {
      label: "Fixed",
      value: all.data === undefined || open.data === undefined ? undefined : `${all.data - open.data}${all.data >= CAPS.issues ? "+" : ""}`,
    },
  ];
  return (
    <div className="flex flex-col gap-4">
      <div className="grid grid-cols-3 gap-3">
        {tiles.map((tile) => (
          <Card key={tile.label}>
            <CardContent className="pt-6">
              <div className="text-3xl font-bold tabular-nums">{tile.value ?? "…"}</div>
              <div className="text-sm text-muted-foreground">{tile.label}</div>
            </CardContent>
          </Card>
        ))}
      </div>
      <div className="flex flex-wrap items-center justify-between gap-2 text-sm">
        <p className="text-muted-foreground">To report a bug, use Create and choose the Bug type.</p>
        <label className="flex items-center gap-2">
          <input type="checkbox" checked={openOnly} onChange={(e) => setOpenOnly(e.target.checked)} /> Only open bugs
        </label>
      </div>
      <IssueList path={base} params={params} sort={sort} onSort={setSort} empty={<NoIssues filtered={openOnly}>No bugs have been reported in this project.</NoIssues>} />
    </div>
  );
}
