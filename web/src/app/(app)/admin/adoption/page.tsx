"use client";

import { useQuery } from "@tanstack/react-query";
import Link from "next/link";

import { ErrorState, Loading } from "@/components/page";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import { apiGet } from "@/lib/api";
import { formatDueDate } from "@/lib/format";

type Adoption = {
  projects: {
    project: { key: string; name: string };
    members: number;
    active_last_7_days: number;
    active_share: number;
    weeks: { week_ending: string; created: number; closed: number }[];
  }[];
  feedback: { use_cases_closed: number; use_cases_open: number; missing_open: number } | null;
};

export default function AdoptionPage() {
  const data = useQuery({ queryKey: ["admin", "adoption"], queryFn: () => apiGet<Adoption>("/admin/adoption") });
  if (data.isPending) return <Loading />;
  if (data.error) return <ErrorState error={data.error} />;
  return (
    <div className="flex flex-col gap-4">
      {data.data.feedback ? (
        <Card>
          <CardHeader>
            <CardTitle>Use cases in the feedback project</CardTitle>
          </CardHeader>
          <CardContent className="flex flex-wrap gap-6 text-sm">
            <span><strong className="text-2xl">{data.data.feedback.use_cases_closed}</strong> working in Planwise</span>
            <span><strong className="text-2xl">{data.data.feedback.use_cases_open}</strong> still open</span>
            <span><strong className="text-2xl">{data.data.feedback.missing_open}</strong> open “Something&apos;s missing” requests</span>
            <Link href="/p/FEED" className="self-center underline">Open the feedback project</Link>
          </CardContent>
        </Card>
      ) : null}
      <Card>
        <CardHeader>
          <CardTitle>Teams</CardTitle>
          <p className="text-sm text-muted-foreground">Active means the person changed something in Planwise in the last 7 days. Nothing here leaves the server.</p>
        </CardHeader>
        <CardContent className="overflow-x-auto">
          <table className="w-full text-left text-sm">
            <thead className="text-muted-foreground">
              <tr className="border-b">
                <th className="py-2 pr-3 font-medium">Project</th>
                <th className="py-2 pr-3 font-medium">Active this week</th>
                {data.data.projects[0]?.weeks.map((w) => (
                  <th key={w.week_ending} className="py-2 pr-3 font-medium">Week to {formatDueDate(w.week_ending, false)}<br />created / finished</th>
                ))}
              </tr>
            </thead>
            <tbody>
              {data.data.projects.map((row) => (
                <tr key={row.project.key} className="border-b last:border-0">
                  <td className="py-2 pr-3"><Link href={`/p/${row.project.key}`} className="font-medium underline">{row.project.name}</Link></td>
                  <td className="py-2 pr-3">{row.active_last_7_days} of {row.members} ({Math.round(row.active_share * 100)}%)</td>
                  {row.weeks.map((w) => <td key={w.week_ending} className="py-2 pr-3 tabular-nums">{w.created} / {w.closed}</td>)}
                </tr>
              ))}
            </tbody>
          </table>
        </CardContent>
      </Card>
      <Card>
        <CardHeader><CardTitle>Export everything</CardTitle></CardHeader>
        <CardContent>
          <a className="inline-flex h-9 items-center rounded-md border border-input bg-card px-3.5 text-sm font-semibold hover:bg-accent" href="/api/v1/admin/export.csv" download>
            Download all items (CSV)
          </a>
        </CardContent>
      </Card>
    </div>
  );
}
