"use client";

import { useQuery } from "@tanstack/react-query";

import { DueDate, IssueLink } from "@/components/issue/bits";
import { ErrorState, Loading } from "@/components/page";
import { useProject } from "@/components/project/context";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import { apiGet } from "@/lib/api";
import type { Category, Issue } from "@/lib/types";
import { cn } from "@/lib/utils";

type Stats = {
  by_status: { id: string; name: string; category: Category; count: number }[];
  by_assignee: { user: { id: string; display_name: string } | null; count: number }[];
  overdue: Issue[];
  open: number;
  created_last_7_days: number;
  closed_last_7_days: number;
};

const BAR = { todo: "bg-slate-400", in_progress: "bg-blue-500", done: "bg-green-600" };

function Bars({ rows }: { rows: { label: string; count: number; color: string }[] }) {
  const max = Math.max(1, ...rows.map((r) => r.count));
  return (
    <ul className="flex flex-col gap-2">
      {rows.map((row) => (
        <li key={row.label} className="grid grid-cols-[8rem_1fr_2.5rem] items-center gap-2 text-sm">
          <span className="truncate">{row.label}</span>
          <span className="h-3 rounded bg-muted" aria-hidden>
            <span className={cn("block h-3 rounded", row.color)} style={{ width: `${(row.count / max) * 100}%` }} />
          </span>
          <span className="text-right tabular-nums">{row.count}</span>
        </li>
      ))}
    </ul>
  );
}

export default function DashboardPage() {
  const { project } = useProject();
  const stats = useQuery({ queryKey: ["project", project.key, "stats"], queryFn: () => apiGet<Stats>(`/projects/${project.key}/stats`) });
  if (stats.isPending) return <Loading />;
  if (stats.error) return <ErrorState error={stats.error} />;
  const s = stats.data;
  return (
    <div className="grid gap-4 lg:grid-cols-2">
      <div className="grid grid-cols-3 gap-3 lg:col-span-2">
        {[
          { label: "Open items", value: s.open },
          { label: "Created in the last 7 days", value: s.created_last_7_days },
          { label: "Finished in the last 7 days", value: s.closed_last_7_days },
        ].map((tile) => (
          <Card key={tile.label}>
            <CardContent className="pt-6">
              <div className="text-3xl font-bold tabular-nums">{tile.value}</div>
              <div className="text-sm text-muted-foreground">{tile.label}</div>
            </CardContent>
          </Card>
        ))}
      </div>
      <Card>
        <CardHeader><CardTitle>By status</CardTitle></CardHeader>
        <CardContent><Bars rows={s.by_status.map((r) => ({ label: r.name, count: r.count, color: BAR[r.category] }))} /></CardContent>
      </Card>
      <Card>
        <CardHeader><CardTitle>Open items by person</CardTitle></CardHeader>
        <CardContent>
          {s.by_assignee.length ? (
            <Bars rows={s.by_assignee.map((r) => ({ label: r.user?.display_name ?? "Unassigned", count: r.count, color: "bg-primary" }))} />
          ) : (
            <p className="text-sm text-muted-foreground">No open items.</p>
          )}
        </CardContent>
      </Card>
      <Card className="lg:col-span-2">
        <CardHeader><CardTitle>Overdue</CardTitle></CardHeader>
        <CardContent>
          {s.overdue.length ? (
            <ul className="flex flex-col divide-y">
              {s.overdue.map((issue) => (
                <li key={issue.id} className="flex flex-wrap items-center gap-2 py-2 text-sm">
                  <IssueLink issueKey={issue.key} className="font-mono text-muted-foreground" />
                  <IssueLink issueKey={issue.key} className="min-w-0 flex-1 truncate font-medium">{issue.title}</IssueLink>
                  <span>{issue.assignee?.display_name ?? "Unassigned"}</span>
                  <DueDate due={issue.due_date} category={issue.status.category} />
                </li>
              ))}
            </ul>
          ) : (
            <p className="text-sm text-muted-foreground">Nothing is overdue.</p>
          )}
        </CardContent>
      </Card>
    </div>
  );
}
