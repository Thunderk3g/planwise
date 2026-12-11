"use client";

/** Home: the signed-in person's view across every project they can see. */
import { useQuery } from "@tanstack/react-query";
import { ArrowRightIcon } from "lucide-react";
import Link from "next/link";
import type { ReactNode } from "react";

import { ColumnChart, FLOW_SERIES, HOURS_SERIES, STATUS_PARTS, StackedBars, formatWeek } from "@/components/charts";
import { DataTable, type Column } from "@/components/data-table";
import { DueDate, IssueLink, StatusBadge } from "@/components/issue/bits";
import { ErrorState, PageHeader, PageSkeleton, StatStrip } from "@/components/page";
import { Progress } from "@/components/project/planning";
import { useMe } from "@/components/session";
import { UserAvatar } from "@/components/user-avatar";
import { Button } from "@/components/ui/button";
import { Card, CardAction, CardContent, CardDescription, CardHeader, CardTitle } from "@/components/ui/card";
import { apiGet } from "@/lib/api";
import { formatDateTime, formatDueDate, relativeTime } from "@/lib/format";
import type { HomeData, Project } from "@/lib/types";

const WEEKDAY = new Intl.DateTimeFormat("en-GB", { weekday: "short", timeZone: "UTC" });

function activity(kind: string, field: string | null): string {
  if (kind === "created") return "created";
  if (kind === "field_changed") return `changed the ${(field ?? "details").replaceAll("_", " ")} of`;
  if (kind === "comment_added") return "commented on";
  if (kind.startsWith("attachment")) return "changed the files on";
  if (kind === "deleted") return "deleted";
  return "updated";
}

/** The link in a card's top right corner that opens the full page for what the card previews. */
function CardLink({ href, children }: { href: string; children: ReactNode }) {
  return (
    <CardAction>
      <Button asChild variant="ghost" size="sm" className="-my-1 -mr-2 text-primary hover:text-primary">
        <Link href={href}>
          {children}
          <ArrowRightIcon aria-hidden />
        </Link>
      </Button>
    </CardAction>
  );
}

function Nothing({ children }: { children: ReactNode }) {
  return <p className="text-sm text-muted-foreground">{children}</p>;
}

const PROJECT_COLUMNS: Column<Project>[] = [
  {
    key: "name",
    header: "Project",
    rowHeader: true,
    sortValue: (project) => project.name,
    cell: (project) => (
      <Link href={`/p/${project.key}/dashboard`} className="font-medium hover:underline">
        <span className="mr-2 font-mono text-xs font-normal text-muted-foreground">{project.key}</span>
        {project.name}
      </Link>
    ),
  },
  {
    key: "owner",
    header: "Owner",
    hideBelow: "md",
    sortValue: (project) => project.owner?.display_name ?? null,
    cell: (project) => <span className="text-muted-foreground">{project.owner?.display_name ?? "No owner"}</span>,
  },
  {
    key: "open",
    header: "Open items",
    align: "right",
    hideBelow: "sm",
    sortValue: (project) => project.open_issues ?? 0,
    cell: (project) => project.open_issues ?? 0,
  },
  {
    key: "progress",
    header: "Complete",
    sortValue: (project) => project.percent_complete ?? 0,
    cell: (project) => <Progress percent={project.percent_complete ?? 0} />,
    className: "w-40",
  },
];

export default function Home() {
  const me = useMe();
  const home = useQuery({ queryKey: ["home"], queryFn: () => apiGet<HomeData>("/home") });
  if (home.isPending) return <PageSkeleton stats />;
  if (home.error) return <ErrorState error={home.error} onRetry={() => void home.refetch()} />;
  const data = home.data;
  const tiles = [
    { label: "My open tasks", value: data.counts.open, href: "/my-work" },
    { label: "Overdue", value: data.counts.overdue, href: "/my-work", danger: data.counts.overdue > 0 },
    { label: "Due in the next 7 days", value: data.counts.due_this_week, href: "/calendar" },
    { label: "Projects", value: data.counts.projects, href: "/projects" },
    { label: "Time to approve", value: data.counts.pending_approvals, href: "/approvals" },
  ];
  const phases = (
    <>
      <CardHeader>
        <CardTitle>Phases ending soon</CardTitle>
        <CardDescription>In the next three weeks.</CardDescription>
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
          <Nothing>No phase ends in the next three weeks.</Nothing>
        )}
      </CardContent>
    </>
  );
  return (
    <>
      <PageHeader title={`Hello, ${me.user.display_name.split(" ")[0]}`} description={`Today is ${formatDueDate(data.today)}.`} />
      <div className="flex flex-col gap-4">
        <StatStrip stats={tiles} />
        <div className="grid items-start gap-4 xl:grid-cols-3">
          <div className="flex min-w-0 flex-col gap-4 xl:col-span-2">
            <Card>
              <CardHeader>
                <CardTitle>My tasks</CardTitle>
                <CardDescription>Open items assigned to you, soonest first.</CardDescription>
                <CardLink href="/my-work">All my work</CardLink>
              </CardHeader>
              <CardContent>
                {data.my_tasks.length ? (
                  <ul className="-my-2 flex flex-col divide-y">
                    {data.my_tasks.map((task) => (
                      <li key={task.id} className="flex flex-wrap items-center gap-x-2 gap-y-1 py-2 text-sm">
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
                  <Nothing>Nothing is assigned to you right now.</Nothing>
                )}
              </CardContent>
            </Card>
            <Card>
              <CardHeader>
                <CardTitle>Work across projects</CardTitle>
                <CardDescription>Items in each project by where they stand.</CardDescription>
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
                      note: p.overdue ? <span className="rounded-full bg-destructive/10 px-1.5 font-medium text-destructive">{p.overdue} overdue</span> : null,
                    }))}
                  />
                ) : (
                  <Nothing>No projects yet.</Nothing>
                )}
              </CardContent>
            </Card>
            <Card>
              <CardHeader>
                <CardTitle>Created and finished</CardTitle>
                <CardDescription>Items across your projects, week by week for the last 8 weeks.</CardDescription>
              </CardHeader>
              <CardContent>
                <ColumnChart
                  label="Items created and finished per week"
                  series={FLOW_SERIES}
                  data={data.trends.weekly.map((w) => ({ label: formatWeek(w.week), values: { created: w.created, finished: w.finished } }))}
                />
              </CardContent>
            </Card>
            <Card className="xl:hidden">{phases}</Card>
            <Card>
              <CardHeader>
                <CardTitle>Projects</CardTitle>
                <CardLink href="/projects">All projects</CardLink>
              </CardHeader>
              <CardContent>
                <DataTable
                  caption="Your projects, with their owner, open items and how much is complete"
                  columns={PROJECT_COLUMNS}
                  rows={data.projects}
                  rowKey={(project) => project.id}
                  empty={<Nothing>You&apos;re not a member of any project yet. Ask your team lead or a Planwise admin to add you.</Nothing>}
                />
              </CardContent>
            </Card>
          </div>
          <div className="grid min-w-0 gap-4 md:grid-cols-2 xl:flex xl:flex-col">
            <Card>
              <CardHeader>
                <CardTitle>My hours this week</CardTitle>
                <CardLink href="/timesheet">My timesheet</CardLink>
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
                  <strong className="tabular-nums">{data.week.total} h</strong> logged this week.
                </p>
              </CardContent>
            </Card>
            <Card>
              <CardHeader>
                <CardTitle>Team hours</CardTitle>
                <CardDescription>Hours logged in your projects per week.</CardDescription>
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
            <Card className="hidden xl:flex">{phases}</Card>
            <Card className="md:col-span-2 xl:col-span-1">
              <CardHeader>
                <CardTitle>Recent activity</CardTitle>
                <CardDescription>What changed in your projects.</CardDescription>
              </CardHeader>
              <CardContent>
                {data.recent.length ? (
                  <ul className="-mr-2 flex max-h-96 flex-col gap-3 overflow-y-auto pr-2 text-sm">
                    {data.recent.map((event) => (
                      <li key={event.id} className="flex gap-2.5">
                        <UserAvatar name={event.actor ?? "Planwise"} className="mt-0.5" />
                        <span className="min-w-0">
                          <strong className="font-medium">{event.actor ?? "Planwise"}</strong> {activity(event.kind, event.field)}{" "}
                          <IssueLink issueKey={event.issue.key} className="font-medium">
                            {event.issue.key} {event.issue.title}
                          </IssueLink>{" "}
                          <time dateTime={event.created_at} title={formatDateTime(event.created_at)} className="text-xs whitespace-nowrap text-muted-foreground">
                            {relativeTime(event.created_at)}
                          </time>
                        </span>
                      </li>
                    ))}
                  </ul>
                ) : (
                  <Nothing>Nothing has happened yet.</Nothing>
                )}
              </CardContent>
            </Card>
          </div>
        </div>
      </div>
    </>
  );
}
