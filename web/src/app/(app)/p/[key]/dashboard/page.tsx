"use client";

import { useQuery } from "@tanstack/react-query";
import { FileTextIcon } from "lucide-react";
import Link from "next/link";

import { ColumnChart, FLOW_SERIES, HOURS_SERIES, formatWeek } from "@/components/charts";
import { DataTable } from "@/components/data-table";
import { DueDate, IssueLink } from "@/components/issue/bits";
import { ErrorState, PageSkeleton, StatStrip } from "@/components/page";
import { useProject } from "@/components/project/context";
import { Progress, dateRange, hours } from "@/components/project/planning";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from "@/components/ui/card";
import { Progress as ProgressBar } from "@/components/ui/progress";
import { UserAvatar } from "@/components/user-avatar";
import { apiGet } from "@/lib/api";
import type { Category, Issue, Rollup, UserBrief, WeekTrend } from "@/lib/types";

type Stats = {
  by_status: { id: string; name: string; category: Category; count: number }[];
  by_assignee: { user: { id: string; display_name: string } | null; count: number }[];
  overdue: Issue[];
  open: number;
  created_last_7_days: number;
  closed_last_7_days: number;
  rollup: Rollup;
  phases: {
    id: string;
    name: string;
    owner: UserBrief | null;
    start_date: string | null;
    end_date: string | null;
    task_count: number;
    done_count: number;
    percent_complete: number;
    estimate_hours: number;
    logged_hours: number;
  }[];
  hours_by_person: { user: UserBrief | null; hours: number; billable_hours: number }[];
  weekly: WeekTrend[];
};

// The theme's chart colours: grey = not started, blue = in progress, green = done.
const BAR = { todo: "var(--chart-3)", in_progress: "var(--chart-1)", done: "var(--chart-2)" };

/** One bar per row, longest first where the server sorts them. The label and the number are text, so the bar itself is decoration. */
function Bars({ rows, label }: { rows: { label: string; count: number; color: string }[]; label: string }) {
  const max = Math.max(1, ...rows.map((r) => r.count));
  return (
    <ul aria-label={label} className="flex flex-col gap-2">
      {rows.map((row) => (
        <li key={row.label} className="grid grid-cols-[minmax(0,8rem)_minmax(0,1fr)_2.5rem] items-center gap-2 text-sm">
          <span className="truncate" title={row.label}>
            {row.label}
          </span>
          <span className="h-3 rounded-sm bg-muted" aria-hidden>
            <span className="block h-3 rounded-sm" style={{ width: `${(row.count / max) * 100}%`, background: row.color }} />
          </span>
          <span className="text-right tabular-nums">{row.count}</span>
        </li>
      ))}
    </ul>
  );
}

function Nothing({ children }: { children: React.ReactNode }) {
  return <p className="text-sm text-muted-foreground">{children}</p>;
}

export default function DashboardPage() {
  const { project } = useProject();
  const stats = useQuery({ queryKey: ["project", project.key, "stats"], queryFn: () => apiGet<Stats>(`/projects/${project.key}/stats`) });
  if (stats.isPending) return <PageSkeleton stats className="[&>div:first-of-type]:hidden" />;
  if (stats.error) return <ErrorState error={stats.error} onRetry={() => void stats.refetch()} />;
  const s = stats.data;
  return (
    <div className="grid min-w-0 gap-4 md:grid-cols-2">
      <Card className="md:col-span-2">
        <CardContent className="flex flex-wrap items-center gap-x-8 gap-y-3">
          <div>
            <div className="text-3xl leading-tight font-bold tabular-nums">{s.rollup.percent_complete}%</div>
            <div className="text-sm text-muted-foreground">of the project is complete</div>
          </div>
          <div className="min-w-40 flex-1">
            <ProgressBar value={Math.min(100, Math.max(0, s.rollup.percent_complete))} aria-label={`${s.rollup.percent_complete}% complete`} />
            <div className="mt-1.5 text-sm text-muted-foreground">
              {s.rollup.done_count} of {s.rollup.task_count} tasks done · {dateRange(project.start_date ?? s.rollup.start_date, project.end_date ?? s.rollup.end_date)}
            </div>
          </div>
          <div className="text-sm">
            <div>
              <strong className="tabular-nums">{hours(s.rollup.logged_hours)}</strong> logged
            </div>
            <div className="text-muted-foreground">of {hours(s.rollup.estimate_hours)} planned</div>
          </div>
          <Button asChild variant="outline" size="sm">
            <Link href={`/reports/status?project=${project.key}`}>
              <FileTextIcon aria-hidden />
              Status report (print or CSV)
            </Link>
          </Button>
        </CardContent>
      </Card>
      <StatStrip
        className="md:col-span-2"
        stats={[
          { label: "Open items", value: s.open },
          { label: "Created in the last 7 days", value: s.created_last_7_days },
          { label: "Finished in the last 7 days", value: s.closed_last_7_days },
        ]}
      />
      <Card>
        <CardHeader>
          <CardTitle>Created and finished</CardTitle>
          <CardDescription>Items per week, the last 8 weeks.</CardDescription>
        </CardHeader>
        <CardContent>
          <ColumnChart
            label="Items created and finished per week"
            series={FLOW_SERIES}
            data={s.weekly.map((w) => ({ label: formatWeek(w.week), values: { created: w.created, finished: w.finished } }))}
          />
        </CardContent>
      </Card>
      <Card>
        <CardHeader>
          <CardTitle>Hours logged</CardTitle>
          <CardDescription>Per week, the last 8 weeks. Rejected time is left out.</CardDescription>
        </CardHeader>
        <CardContent>
          <ColumnChart
            label="Hours logged per week"
            series={HOURS_SERIES}
            format={(n) => `${Math.round(n * 10) / 10}`}
            data={s.weekly.map((w) => ({ label: formatWeek(w.week), values: { hours: w.hours } }))}
          />
        </CardContent>
      </Card>
      <Card>
        <CardHeader>
          <CardTitle>By status</CardTitle>
          <CardDescription>How many items are in each status.</CardDescription>
        </CardHeader>
        <CardContent>
          <Bars label="Items by status" rows={s.by_status.map((r) => ({ label: r.name, count: r.count, color: BAR[r.category] }))} />
        </CardContent>
      </Card>
      <Card>
        <CardHeader>
          <CardTitle>Open items by person</CardTitle>
          <CardDescription>Who the unfinished items are assigned to.</CardDescription>
        </CardHeader>
        <CardContent>
          {s.by_assignee.length ? (
            <Bars label="Open items by person" rows={s.by_assignee.map((r) => ({ label: r.user?.display_name ?? "Unassigned", count: r.count, color: "var(--chart-2)" }))} />
          ) : (
            <Nothing>No open items.</Nothing>
          )}
        </CardContent>
      </Card>
      {s.phases.length ? (
        <Card className="md:col-span-2">
          <CardHeader>
            <CardTitle>Phases</CardTitle>
            <CardDescription>Each stage of the project, with its tasks, hours and progress.</CardDescription>
          </CardHeader>
          <CardContent>
            <DataTable
              caption="Phases of the project, with owner, dates, tasks done, hours and progress"
              rows={s.phases}
              rowKey={(phase) => phase.id}
              columns={[
                {
                  key: "name",
                  header: "Phase",
                  rowHeader: true,
                  cell: (phase) => (
                    <>
                      <span className="font-medium break-words">{phase.name}</span>
                      <span className="mt-0.5 block text-xs text-muted-foreground lg:hidden">{dateRange(phase.start_date, phase.end_date)}</span>
                    </>
                  ),
                },
                {
                  key: "owner",
                  header: "Owner",
                  hideBelow: "md",
                  cell: (phase) =>
                    phase.owner ? (
                      <span className="inline-flex items-center gap-1.5">
                        <UserAvatar name={phase.owner.display_name} />
                        {phase.owner.display_name}
                      </span>
                    ) : (
                      <span className="text-muted-foreground">No owner</span>
                    ),
                },
                { key: "dates", header: "Dates", hideBelow: "lg", cell: (phase) => <span className="text-muted-foreground">{dateRange(phase.start_date, phase.end_date)}</span> },
                { key: "tasks", header: "Tasks done", align: "right", hideBelow: "sm", cell: (phase) => `${phase.done_count}/${phase.task_count}` },
                { key: "hours", header: "Hours logged / planned", align: "right", hideBelow: "sm", cell: (phase) => `${hours(phase.logged_hours)} / ${hours(phase.estimate_hours)}` },
                { key: "progress", header: "Progress", className: "w-40", cell: (phase) => <Progress percent={phase.percent_complete} className="max-sm:[&>span:first-child]:w-14" /> },
              ]}
            />
          </CardContent>
        </Card>
      ) : null}
      {s.hours_by_person.length ? (
        <Card className="md:col-span-2">
          <CardHeader>
            <CardTitle>Hours logged by person</CardTitle>
            <CardDescription>All the time logged on this project. Rejected time is left out.</CardDescription>
          </CardHeader>
          <CardContent>
            <Bars label="Hours logged by person" rows={s.hours_by_person.map((r) => ({ label: r.user?.display_name ?? "Someone", count: Math.round(r.hours * 10) / 10, color: "var(--chart-2)" }))} />
          </CardContent>
        </Card>
      ) : null}
      <Card className="md:col-span-2">
        <CardHeader>
          <CardTitle>Overdue</CardTitle>
          <CardDescription>Open items past their due date.</CardDescription>
        </CardHeader>
        <CardContent>
          {s.overdue.length ? (
            <ul className="-my-2 flex flex-col divide-y">
              {s.overdue.map((issue) => (
                <li key={issue.id} className="flex flex-wrap items-center gap-x-2 gap-y-1 py-2 text-sm">
                  <IssueLink issueKey={issue.key} className="font-mono text-xs text-muted-foreground" />
                  <IssueLink issueKey={issue.key} className="min-w-40 flex-1 truncate font-medium">{issue.title}</IssueLink>
                  <span className={issue.assignee ? undefined : "text-muted-foreground"}>{issue.assignee?.display_name ?? "Unassigned"}</span>
                  <DueDate due={issue.due_date} category={issue.status.category} />
                </li>
              ))}
            </ul>
          ) : (
            <Nothing>Nothing is overdue.</Nothing>
          )}
        </CardContent>
      </Card>
    </div>
  );
}
