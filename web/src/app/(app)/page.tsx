"use client";

/** Home: the signed-in person's view across every project they can see. */
import { useQuery } from "@tanstack/react-query";
import Link from "next/link";

import { DueDate, IssueLink, StatusBadge } from "@/components/issue/bits";
import { ErrorState, Loading, PageHeader } from "@/components/page";
import { Progress } from "@/components/project/planning";
import { useMe } from "@/components/session";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import { apiGet } from "@/lib/api";
import { formatDueDate, relativeTime } from "@/lib/format";
import type { HomeData } from "@/lib/types";
import { cn } from "@/lib/utils";

const WEEKDAY = new Intl.DateTimeFormat("en-GB", { weekday: "short", timeZone: "UTC" });

function activity(kind: string, field: string | null): string {
  if (kind === "created") return "created";
  if (kind === "field_changed") return `changed the ${(field ?? "details").replaceAll("_", " ")} of`;
  if (kind === "comment_added") return "commented on";
  if (kind.startsWith("attachment")) return "changed the files on";
  if (kind === "deleted") return "deleted";
  return "updated";
}

export default function Home() {
  const me = useMe();
  const home = useQuery({ queryKey: ["home"], queryFn: () => apiGet<HomeData>("/home") });
  if (home.isPending) return <Loading />;
  if (home.error) return <ErrorState error={home.error} />;
  const data = home.data;
  const tiles = [
    { label: "My open tasks", value: data.counts.open, href: "/my-work" },
    { label: "Overdue", value: data.counts.overdue, href: "/my-work", danger: data.counts.overdue > 0 },
    { label: "Due in the next 7 days", value: data.counts.due_this_week, href: "/calendar" },
    { label: "Projects", value: data.counts.projects, href: "/projects" },
    { label: "Time to approve", value: data.counts.pending_approvals, href: "/approvals" },
  ];
  const maxHours = Math.max(8, ...data.week.days.map((d) => d.hours));
  return (
    <>
      <PageHeader title={`Hello, ${me.user.display_name.split(" ")[0]}`} description={`Today is ${formatDueDate(data.today)}.`} />
      <div className="grid gap-4 lg:grid-cols-3">
        <div className="grid grid-cols-2 gap-3 sm:grid-cols-5 lg:col-span-3">
          {tiles.map((tile) => (
            <Link key={tile.label} href={tile.href} className="rounded-lg border bg-card p-4 shadow-sm transition-colors hover:border-ring">
              <div className={cn("text-3xl font-bold tabular-nums", tile.danger && "text-danger")}>{tile.value}</div>
              <div className="text-sm text-muted-foreground">{tile.label}</div>
            </Link>
          ))}
        </div>
        <Card className="lg:col-span-2">
          <CardHeader>
            <CardTitle>My tasks</CardTitle>
          </CardHeader>
          <CardContent>
            {data.my_tasks.length ? (
              <ul className="flex flex-col divide-y">
                {data.my_tasks.map((task) => (
                  <li key={task.id} className="flex flex-wrap items-center gap-2 py-2 text-sm">
                    <IssueLink issueKey={task.key} className="font-mono text-xs text-muted-foreground" />
                    <IssueLink issueKey={task.key} className="min-w-0 flex-1 truncate font-medium">
                      {task.title}
                    </IssueLink>
                    <span className="hidden text-muted-foreground sm:inline">{task.project.name}</span>
                    <StatusBadge status={task.status} />
                    <DueDate due={task.due_date} category={task.status.category} />
                  </li>
                ))}
              </ul>
            ) : (
              <p className="text-sm text-muted-foreground">Nothing is assigned to you right now.</p>
            )}
            <Link href="/my-work" className="mt-3 inline-block text-sm underline">
              See all my work
            </Link>
          </CardContent>
        </Card>
        <Card>
          <CardHeader>
            <CardTitle>My hours this week</CardTitle>
          </CardHeader>
          <CardContent>
            <div className="flex h-32 items-end gap-2" role="img" aria-label={`${data.week.total} hours logged this week`}>
              {data.week.days.map((day) => (
                <div key={day.date} className="flex flex-1 flex-col items-center gap-1">
                  <span className="text-xs tabular-nums text-muted-foreground">{day.hours || ""}</span>
                  <span className={cn("w-full rounded-t", day.date === data.today ? "bg-primary" : "bg-primary/50")} style={{ height: `${Math.max(2, (day.hours / maxHours) * 84)}px` }} />
                  <span className="text-xs text-muted-foreground">{WEEKDAY.format(new Date(`${day.date}T00:00:00Z`))}</span>
                </div>
              ))}
            </div>
            <p className="mt-3 text-sm">
              <strong className="tabular-nums">{data.week.total} h</strong> logged.{" "}
              <Link href="/timesheet" className="underline">
                Open my timesheet
              </Link>
            </p>
          </CardContent>
        </Card>
        <Card className="lg:col-span-2">
          <CardHeader>
            <CardTitle>Projects</CardTitle>
          </CardHeader>
          <CardContent>
            {data.projects.length ? (
              <ul className="flex flex-col divide-y">
                {data.projects.map((project) => (
                  <li key={project.id} className="grid grid-cols-[minmax(0,1fr)_auto] items-center gap-x-4 gap-y-1 py-2 text-sm sm:grid-cols-[minmax(0,1fr)_9rem_6rem_9rem]">
                    <Link href={`/p/${project.key}/dashboard`} className="truncate font-medium hover:underline">
                      <span className="mr-2 font-mono text-xs text-muted-foreground">{project.key}</span>
                      {project.name}
                    </Link>
                    <span className="hidden truncate text-muted-foreground sm:block">{project.owner?.display_name ?? "No owner"}</span>
                    <span className="hidden text-muted-foreground sm:block">{project.open_issues ?? 0} open</span>
                    <Progress percent={project.percent_complete ?? 0} />
                  </li>
                ))}
              </ul>
            ) : (
              <p className="text-sm text-muted-foreground">You&apos;re not a member of any project yet.</p>
            )}
          </CardContent>
        </Card>
        <Card>
          <CardHeader>
            <CardTitle>Phases ending soon</CardTitle>
          </CardHeader>
          <CardContent>
            {data.upcoming_phases.length ? (
              <ul className="flex flex-col gap-2 text-sm">
                {data.upcoming_phases.map((phase) => (
                  <li key={phase.id} className="flex items-baseline justify-between gap-2">
                    <Link href={`/p/${phase.project.key}/tasks`} className="min-w-0 truncate hover:underline">
                      <span className="font-medium">{phase.name}</span> <span className="text-muted-foreground">{phase.project.name}</span>
                    </Link>
                    <span className="whitespace-nowrap text-muted-foreground">{formatDueDate(phase.end_date, false)}</span>
                  </li>
                ))}
              </ul>
            ) : (
              <p className="text-sm text-muted-foreground">No phase ends in the next three weeks.</p>
            )}
          </CardContent>
        </Card>
        <Card className="lg:col-span-3">
          <CardHeader>
            <CardTitle>Recent activity</CardTitle>
          </CardHeader>
          <CardContent>
            {data.recent.length ? (
              <ul className="flex flex-col gap-2 text-sm">
                {data.recent.map((event) => (
                  <li key={event.id} className="flex flex-wrap items-baseline gap-x-2">
                    <span>
                      <strong>{event.actor ?? "Planwise"}</strong>{" "}
                      {activity(event.kind, event.field)}{" "}
                      <IssueLink issueKey={event.issue.key} className="font-medium">
                        {event.issue.key} {event.issue.title}
                      </IssueLink>
                    </span>
                    <time dateTime={event.created_at} className="text-xs text-muted-foreground">
                      {relativeTime(event.created_at)}
                    </time>
                  </li>
                ))}
              </ul>
            ) : (
              <p className="text-sm text-muted-foreground">Nothing has happened yet.</p>
            )}
          </CardContent>
        </Card>
      </div>
    </>
  );
}
