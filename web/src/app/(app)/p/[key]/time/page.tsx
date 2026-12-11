"use client";

import { useQuery } from "@tanstack/react-query";
import { ClockIcon, LayersIcon } from "lucide-react";
import Link from "next/link";

import { DataTable } from "@/components/data-table";
import { EmptyState, ErrorState, PageSkeleton, Section, StatStrip } from "@/components/page";
import { useProject } from "@/components/project/context";
import { Progress, hours } from "@/components/project/planning";
import { UserAvatar } from "@/components/user-avatar";
import { apiGet } from "@/lib/api";
import type { Rollup, UserBrief } from "@/lib/types";
import { cn } from "@/lib/utils";

type Stats = {
  rollup: Rollup;
  phases: { id: string; name: string; percent_complete: number; estimate_hours: number; logged_hours: number }[];
  hours_by_person: { user: UserBrief | null; hours: number; billable_hours: number }[];
};

/** Time logged in this project: by person and by phase, against the plan. */
export default function ProjectTimePage() {
  const { project } = useProject();
  const stats = useQuery({ queryKey: ["project", project.key, "stats"], queryFn: () => apiGet<Stats>(`/projects/${project.key}/stats`) });
  if (stats.isPending) return <PageSkeleton stats />;
  if (stats.error) return <ErrorState error={stats.error} onRetry={() => void stats.refetch()} />;
  const s = stats.data;
  const billable = s.hours_by_person.reduce((sum, row) => sum + row.billable_hours, 0);
  const max = Math.max(1, ...s.hours_by_person.map((row) => row.hours));
  const tiles = [
    { label: "Hours planned", value: hours(s.rollup.estimate_hours) },
    { label: "Hours logged", value: hours(s.rollup.logged_hours) },
    { label: "Billable hours", value: hours(billable) },
  ];
  return (
    <div className="flex min-w-0 flex-col gap-6">
      <StatStrip stats={tiles} />
      <div className="grid items-start gap-6 xl:grid-cols-2">
        <Section title="Hours by person" className="min-w-0">
          {s.hours_by_person.length ? (
            <ul className="flex flex-col divide-y rounded-lg border bg-card text-sm">
              {s.hours_by_person.map((row) => (
                <li key={row.user?.id ?? "none"} className="grid grid-cols-[minmax(0,10rem)_minmax(0,1fr)_3.5rem] items-center gap-3 px-3 py-2.5">
                  <span className="flex min-w-0 items-center gap-2">
                    <UserAvatar name={row.user?.display_name ?? "Someone"} />
                    <span className="truncate">{row.user?.display_name ?? "Someone"}</span>
                  </span>
                  <span className="h-2 overflow-hidden rounded-full bg-muted" aria-hidden>
                    <span className="block h-full rounded-full bg-primary" style={{ width: `${(row.hours / max) * 100}%` }} />
                  </span>
                  <span className="text-right tabular-nums">{hours(row.hours)}</span>
                </li>
              ))}
            </ul>
          ) : (
            <EmptyState compact headingLevel="h3" icon={<ClockIcon />} title="No time logged yet">
              Open a task and use its Time tab, or fill in the week on your timesheet.
            </EmptyState>
          )}
        </Section>
        <Section title="Planned and logged by phase" className="min-w-0">
          <DataTable
            caption="For each phase: hours planned, hours logged, and how much of it is done"
            columns={[
              { key: "phase", header: "Phase", rowHeader: true, cell: (phase) => phase.name },
              { key: "planned", header: "Planned", align: "right", cell: (phase) => hours(phase.estimate_hours) },
              {
                key: "logged",
                header: "Logged",
                align: "right",
                cell: (phase) => {
                  const over = phase.logged_hours > phase.estimate_hours && Boolean(phase.estimate_hours);
                  return (
                    <span className={cn(over && "font-medium text-destructive")}>
                      {hours(phase.logged_hours)}
                      {over ? <span className="sr-only"> (more than planned)</span> : null}
                    </span>
                  );
                },
              },
              {
                key: "done",
                header: "Done",
                // A phone has room for the figure only; the bar joins it on a wider screen.
                cell: (phase) => (
                  <>
                    <Progress percent={phase.percent_complete} className="max-sm:hidden" />
                    <span className="text-muted-foreground tabular-nums sm:hidden">{phase.percent_complete}%</span>
                  </>
                ),
              },
            ]}
            rows={s.phases}
            rowKey={(phase) => phase.id}
            empty={
              <EmptyState compact headingLevel="h3" icon={<LayersIcon />} title="No phases yet">
                Phases are added on the Tasks tab. Their planned and logged hours then show here.
              </EmptyState>
            }
          />
        </Section>
      </div>
      <p className="text-sm text-muted-foreground">
        Log your own time on a task&apos;s Time tab, or fill in the week on{" "}
        <Link href="/timesheet" className="font-medium text-primary hover:underline">
          your timesheet
        </Link>
        . Project admins approve time on{" "}
        <Link href="/approvals" className="font-medium text-primary hover:underline">
          Approvals
        </Link>
        .
      </p>
    </div>
  );
}
