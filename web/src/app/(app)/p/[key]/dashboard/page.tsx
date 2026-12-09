"use client";

import { useQuery } from "@tanstack/react-query";
import Link from "next/link";

import { ColumnChart, FLOW_SERIES, HOURS_SERIES, formatWeek } from "@/components/charts";
import { DueDate, IssueLink } from "@/components/issue/bits";
import { ErrorState, Loading, StatStrip } from "@/components/page";
import { useProject } from "@/components/project/context";
import { Progress, dateRange, hours } from "@/components/project/planning";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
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

const BAR = { todo: "var(--chart-grey)", in_progress: "var(--chart-blue)", done: "var(--chart-green)" };

function Bars({ rows }: { rows: { label: string; count: number; color: string }[] }) {
  const max = Math.max(1, ...rows.map((r) => r.count));
  return (
    <ul className="flex flex-col gap-2">
      {rows.map((row) => (
        <li key={row.label} className="grid grid-cols-[8rem_1fr_2.5rem] items-center gap-2 text-sm">
          <span className="truncate">{row.label}</span>
          <span className="h-3 rounded-[4px] bg-muted/70" aria-hidden>
            <span className="block h-3 rounded-[4px]" style={{ width: `${(row.count / max) * 100}%`, background: row.color }} />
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
    <div className="grid gap-4 md:grid-cols-2">
      <Card className="md:col-span-2">
        <CardContent className="flex flex-wrap items-center gap-x-8 gap-y-2 pt-5">
          <div>
            <div className="text-3xl font-bold tabular-nums">{s.rollup.percent_complete}%</div>
            <div className="text-sm text-muted-foreground">of the project is complete</div>
          </div>
          <div className="min-w-40 flex-1">
            <div className="h-2 overflow-hidden rounded-full bg-muted" role="img" aria-label={`${s.rollup.percent_complete}% complete`}>
              <div className="h-2 rounded-full bg-primary" style={{ width: `${s.rollup.percent_complete}%` }} />
            </div>
            <div className="mt-1 text-sm text-muted-foreground">
              {s.rollup.done_count} of {s.rollup.task_count} tasks done · {dateRange(project.start_date ?? s.rollup.start_date, project.end_date ?? s.rollup.end_date)}
            </div>
          </div>
          <div className="text-sm">
            <div>
              <strong className="tabular-nums">{hours(s.rollup.logged_hours)}</strong> logged
            </div>
            <div className="text-muted-foreground">of {hours(s.rollup.estimate_hours)} planned</div>
          </div>
          <Link href={`/reports/status?project=${project.key}`} className="text-sm underline">
            Status report (print or CSV)
          </Link>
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
          <p className="text-sm text-muted-foreground">Items per week, the last 8 weeks.</p>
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
          <p className="text-sm text-muted-foreground">Per week, the last 8 weeks. Rejected time is left out.</p>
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
        <CardHeader><CardTitle>By status</CardTitle></CardHeader>
        <CardContent><Bars rows={s.by_status.map((r) => ({ label: r.name, count: r.count, color: BAR[r.category] }))} /></CardContent>
      </Card>
      <Card>
        <CardHeader><CardTitle>Open items by person</CardTitle></CardHeader>
        <CardContent>
          {s.by_assignee.length ? (
            <Bars rows={s.by_assignee.map((r) => ({ label: r.user?.display_name ?? "Unassigned", count: r.count, color: "var(--chart-green)" }))} />
          ) : (
            <p className="text-sm text-muted-foreground">No open items.</p>
          )}
        </CardContent>
      </Card>
      {s.phases.length ? (
        <Card className="md:col-span-2">
          <CardHeader><CardTitle>Phases</CardTitle></CardHeader>
          <CardContent>
            <div className="overflow-x-auto">
              <table className="w-full text-left text-sm">
                <thead className="text-muted-foreground">
                  <tr>
                    <th scope="col" className="py-1 font-medium">Phase</th>
                    <th scope="col" className="py-1 font-medium">Owner</th>
                    <th scope="col" className="py-1 font-medium">Dates</th>
                    <th scope="col" className="py-1 text-right font-medium">Tasks</th>
                    <th scope="col" className="py-1 text-right font-medium">Hours</th>
                    <th scope="col" className="py-1 pl-4 font-medium">Progress</th>
                  </tr>
                </thead>
                <tbody>
                  {s.phases.map((phase) => (
                    <tr key={phase.id} className="border-t">
                      <td className="py-2 font-medium">{phase.name}</td>
                      <td className="py-2">{phase.owner?.display_name ?? ""}</td>
                      <td className="py-2 whitespace-nowrap text-muted-foreground">{dateRange(phase.start_date, phase.end_date)}</td>
                      <td className="py-2 text-right tabular-nums">{phase.done_count}/{phase.task_count}</td>
                      <td className="py-2 text-right tabular-nums">{hours(phase.logged_hours)} / {hours(phase.estimate_hours)}</td>
                      <td className="py-2 pl-4"><Progress percent={phase.percent_complete} /></td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </CardContent>
        </Card>
      ) : null}
      {s.hours_by_person.length ? (
        <Card className="md:col-span-2">
          <CardHeader><CardTitle>Hours logged by person</CardTitle></CardHeader>
          <CardContent>
            <Bars rows={s.hours_by_person.map((r) => ({ label: r.user?.display_name ?? "Someone", count: Math.round(r.hours * 10) / 10, color: "var(--chart-green)" }))} />
          </CardContent>
        </Card>
      ) : null}
      <Card className="md:col-span-2">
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
