"use client";

/** Home: the signed-in person's view across every project they can see. */
import { useQuery } from "@tanstack/react-query";
import Link from "next/link";

import { ColumnChart, FLOW_SERIES, HOURS_SERIES, STATUS_PARTS, StackedBars, formatWeek } from "@/components/charts";
import { DueDate, IssueLink, StatusBadge } from "@/components/issue/bits";
import { ErrorState, Loading, PageHeader, StatStrip } from "@/components/page";
import { Progress } from "@/components/project/planning";
import { useMe } from "@/components/session";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import { apiGet } from "@/lib/api";
import { formatDueDate, relativeTime } from "@/lib/format";
import type { HomeData } from "@/lib/types";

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
  return (
    <>
      <PageHeader title={`Hello, ${me.user.display_name.split(" ")[0]}`} description={`Today is ${formatDueDate(data.today)}.`} />
      <div className="flex flex-col gap-4">
        <StatStrip stats={tiles} />
        <div className="grid items-start gap-4 xl:grid-cols-3">
          <div className="flex min-w-0 flex-col gap-4 xl:col-span-2">
            <Card>
              <CardHeader>
                <CardTitle>Work across projects</CardTitle>
                <p className="text-sm text-muted-foreground">Items in each project by where they stand.</p>
              </CardHeader>
              <CardContent>
                {data.trends.by_project.length ? (
                  <StackedBars
                    label="Items in each project by status"
                    parts={STATUS_PARTS}
                    rows={data.trends.by_project.map((p) => ({
                      label: p.name,
                      href: `/p/${p.key}/dashboard`,
                      values: { todo: p.todo, in_progress: p.in_progress, done: p.done },
                      note: p.overdue ? <span className="rounded-full bg-danger/10 px-1.5 font-medium text-danger">{p.overdue} overdue</span> : null,
                    }))}
                  />
                ) : (
                  <p className="text-sm text-muted-foreground">No projects yet.</p>
                )}
              </CardContent>
            </Card>
            <Card>
              <CardHeader>
                <CardTitle>Created and finished</CardTitle>
                <p className="text-sm text-muted-foreground">Items across your projects, week by week for the last 8 weeks.</p>
              </CardHeader>
              <CardContent>
                <ColumnChart
                  label="Items created and finished per week"
                  series={FLOW_SERIES}
                  data={data.trends.weekly.map((w) => ({ label: formatWeek(w.week), values: { created: w.created, finished: w.finished } }))}
                />
              </CardContent>
            </Card>
            <Card>
              <CardHeader>
                <CardTitle>My tasks</CardTitle>
              </CardHeader>
              <CardContent>
                {data.my_tasks.length ? (
                  <ul className="flex flex-col divide-y">
                    {data.my_tasks.map((task) => (
                      <li key={task.id} className="flex flex-wrap items-center gap-2 py-2 text-sm">
                        <IssueLink issueKey={task.key} className="font-mono text-xs text-muted-foreground" />
                        <IssueLink issueKey={task.key} className="min-w-40 flex-1 truncate font-medium">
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
            <Card className="xl:hidden">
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
            <Card>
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
          </div>
          <div className="grid min-w-0 gap-4 md:grid-cols-2 xl:flex xl:flex-col">
            <Card>
              <CardHeader>
                <CardTitle>My hours this week</CardTitle>
              </CardHeader>
              <CardContent>
                <ColumnChart
                  label="My hours this week"
                  series={HOURS_SERIES}
                  height={128}
                  format={(n) => `${Math.round(n * 10) / 10}`}
                  data={data.week.days.map((day) => ({ label: WEEKDAY.format(new Date(`${day.date}T00:00:00Z`)), values: { hours: day.hours } }))}
                />
                <p className="mt-3 text-sm">
                  <strong className="tabular-nums">{data.week.total} h</strong> logged.{" "}
                  <Link href="/timesheet" className="underline">
                    Open my timesheet
                  </Link>
                </p>
              </CardContent>
            </Card>
            <Card>
              <CardHeader>
                <CardTitle>Team hours</CardTitle>
                <p className="text-sm text-muted-foreground">Hours logged in your projects per week.</p>
              </CardHeader>
              <CardContent>
                <ColumnChart
                  label="Hours logged per week"
                  series={HOURS_SERIES}
                  format={(n) => `${Math.round(n * 10) / 10}`}
                  data={data.trends.weekly.map((w) => ({ label: formatWeek(w.week), values: { hours: w.hours } }))}
                />
              </CardContent>
            </Card>
            <Card className="hidden xl:block">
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
            <Card className="md:col-span-2 xl:col-span-1">
              <CardHeader>
                <CardTitle>Recent activity</CardTitle>
              </CardHeader>
              <CardContent>
                {data.recent.length ? (
                  <ul className="flex max-h-96 flex-col gap-2 overflow-y-auto text-sm">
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
        </div>
      </div>
    </>
  );
}
