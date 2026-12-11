"use client";

import { useQuery } from "@tanstack/react-query";
import Link from "next/link";

import { ErrorState, Loading } from "@/components/page";
import { useProject } from "@/components/project/context";
import { Progress, hours } from "@/components/project/planning";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import { apiGet } from "@/lib/api";
import type { Rollup, UserBrief } from "@/lib/types";

type Stats = {
  rollup: Rollup;
  phases: { id: string; name: string; percent_complete: number; estimate_hours: number; logged_hours: number }[];
  hours_by_person: { user: UserBrief | null; hours: number; billable_hours: number }[];
};

/** Time logged in this project: by person and by phase, against the plan. */
export default function ProjectTimePage() {
  const { project } = useProject();
  const stats = useQuery({ queryKey: ["project", project.key, "stats"], queryFn: () => apiGet<Stats>(`/projects/${project.key}/stats`) });
  if (stats.isPending) return <Loading />;
  if (stats.error) return <ErrorState error={stats.error} />;
  const s = stats.data;
  const billable = s.hours_by_person.reduce((sum, row) => sum + row.billable_hours, 0);
  const max = Math.max(1, ...s.hours_by_person.map((row) => row.hours));
  const tiles = [
    { label: "Hours planned", value: hours(s.rollup.estimate_hours) },
    { label: "Hours logged", value: hours(s.rollup.logged_hours) },
    { label: "Billable hours", value: hours(billable) },
  ];
  return (
    <div className="grid gap-4 md:grid-cols-2">
      <div className="grid grid-cols-3 gap-2 sm:gap-3 md:col-span-2">
        {tiles.map((tile) => (
          <Card key={tile.label}>
            <CardContent className="px-3 pt-3 pb-3 sm:px-5 sm:pt-4 sm:pb-4">
              <div className="whitespace-nowrap text-xl font-bold tabular-nums sm:text-3xl">{tile.value}</div>
              <div className="text-sm text-muted-foreground">{tile.label}</div>
            </CardContent>
          </Card>
        ))}
      </div>
      <Card>
        <CardHeader>
          <CardTitle>Hours by person</CardTitle>
        </CardHeader>
        <CardContent>
          {s.hours_by_person.length ? (
            <ul className="flex flex-col gap-2">
              {s.hours_by_person.map((row) => (
                <li key={row.user?.id ?? "none"} className="grid grid-cols-[9rem_1fr_4rem] items-center gap-2 text-sm">
                  <span className="truncate">{row.user?.display_name ?? "Someone"}</span>
                  <span className="h-3 rounded bg-muted" aria-hidden>
                    <span className="block h-3 rounded bg-primary" style={{ width: `${(row.hours / max) * 100}%` }} />
                  </span>
                  <span className="text-right tabular-nums">{hours(row.hours)}</span>
                </li>
              ))}
            </ul>
          ) : (
            <p className="text-sm text-muted-foreground">No time has been logged yet. Open a task and use the Time tab.</p>
          )}
        </CardContent>
      </Card>
      <Card>
        <CardHeader>
          <CardTitle>Planned and logged by phase</CardTitle>
        </CardHeader>
        <CardContent>
          {s.phases.length ? (
            <table className="w-full text-left text-sm">
              <thead className="text-muted-foreground">
                <tr>
                  <th scope="col" className="py-1 font-medium">Phase</th>
                  <th scope="col" className="py-1 text-right font-medium">Planned</th>
                  <th scope="col" className="py-1 text-right font-medium">Logged</th>
                  <th scope="col" className="py-1 pl-4 font-medium">Done</th>
                </tr>
              </thead>
              <tbody>
                {s.phases.map((phase) => (
                  <tr key={phase.id} className="border-t">
                    <td className="py-2">{phase.name}</td>
                    <td className="py-2 text-right tabular-nums">{hours(phase.estimate_hours)}</td>
                    <td className={`py-2 text-right tabular-nums ${phase.logged_hours > phase.estimate_hours && phase.estimate_hours ? "font-medium text-danger" : ""}`}>{hours(phase.logged_hours)}</td>
                    <td className="py-2 pl-4"><Progress percent={phase.percent_complete} /></td>
                  </tr>
                ))}
              </tbody>
            </table>
          ) : (
            <p className="text-sm text-muted-foreground">This project has no phases yet.</p>
          )}
        </CardContent>
      </Card>
      <p className="text-sm text-muted-foreground md:col-span-2">
        Log your own time on a task&apos;s Time tab, or fill in the week on{" "}
        <Link href="/timesheet" className="underline">your timesheet</Link>. Project admins approve time on{" "}
        <Link href="/approvals" className="underline">Approvals</Link>.
      </p>
    </div>
  );
}
