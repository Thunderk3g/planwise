"use client";

/**
 * A read-only Gantt chart: one row per phase, task list, task and sub-task, a bar from start
 * to due date coloured by status, a line for today and arrows for "waits for" links.
 * Dates are changed on the task page.
 */
import { ChartGanttIcon } from "lucide-react";
import Link from "next/link";
import { useCallback, useRef, useState } from "react";

import { SwitchField } from "@/components/form";
import { EmptyState, ErrorState } from "@/components/page";
import { useProject } from "@/components/project/context";
import { useOutline } from "@/components/project/planning";
import { Alert } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { Skeleton } from "@/components/ui/skeleton";
import { addDays, formatDueDate, todayIso } from "@/lib/format";
import { isOverdue } from "@/lib/issues";
import type { Issue, Outline } from "@/lib/types";
import { cn } from "@/lib/utils";

const ZOOMS = { day: { label: "Days", width: 30 }, week: { label: "Weeks", width: 14 }, month: { label: "Months", width: 5 } } as const;
type Zoom = keyof typeof ZOOMS;
const ROW = 34;
/**
 * The most days the chart draws. Without a limit one task dated years away by mistake makes
 * the chart draw thousands of day cells in every row, and the page stops responding.
 */
const MAX_DAYS = 730;
const LEFT = 300;
const monthFormat = new Intl.DateTimeFormat("en-GB", { month: "short", year: "numeric", timeZone: "UTC" });

type Row = {
  id: string;
  kind: "phase" | "list" | "task" | "sub";
  label: string;
  href?: string;
  start: string | null;
  end: string | null;
  percent: number;
  task?: Issue;
};

function daysBetween(a: string, b: string): number {
  return Math.round((Date.parse(`${b}T00:00:00Z`) - Date.parse(`${a}T00:00:00Z`)) / 86_400_000);
}

function buildRows(data: Outline, hideDone: boolean): Row[] {
  const rows: Row[] = [];
  const visible = (t: Issue) => !hideDone || t.status.category !== "done";
  const taskRows = (tasks: Issue[]) => {
    for (const task of tasks.filter(visible)) {
      rows.push({ id: task.id, kind: "task", label: `${task.key} ${task.title}`, href: `/i/${task.key}`, start: task.start_date ?? task.due_date, end: task.due_date ?? task.start_date, percent: task.percent_complete, task });
      for (const sub of data.tasks.filter((t) => t.parent_task?.id === task.id).filter(visible)) {
        rows.push({ id: sub.id, kind: "sub", label: `${sub.key} ${sub.title}`, href: `/i/${sub.key}`, start: sub.start_date ?? sub.due_date, end: sub.due_date ?? sub.start_date, percent: sub.percent_complete, task: sub });
      }
    }
  };
  const listRows = (phaseId: string | null) => {
    for (const list of data.task_lists.filter((l) => l.phase_id === phaseId)) {
      rows.push({ id: list.id, kind: "list", label: list.name, start: list.rollup.start_date, end: list.rollup.end_date, percent: list.rollup.percent_complete });
      taskRows(data.tasks.filter((t) => t.task_list?.id === list.id && !t.parent_task));
    }
  };
  for (const phase of data.phases) {
    rows.push({ id: phase.id, kind: "phase", label: phase.name, start: phase.start_date ?? phase.rollup.start_date, end: phase.end_date ?? phase.rollup.end_date, percent: phase.rollup.percent_complete });
    listRows(phase.id);
  }
  listRows(null);
  const loose = data.tasks.filter((t) => !t.task_list && !t.parent_task && t.type !== "epic" && (t.start_date || t.due_date));
  if (loose.length) {
    rows.push({ id: "loose", kind: "list", label: "Not in a task list", start: null, end: null, percent: 0 });
    taskRows(loose);
  }
  return rows;
}

// The chart tokens, so the bars read in light and in dark: grey = not started, blue = in
// progress, green = done; red (the token for problems) = overdue. Each sets its own text
// colour, because white is too faint on the grey and on the dark theme's brighter colours.
const BAR = {
  todo: "bg-chart-3 text-foreground dark:text-background",
  in_progress: "bg-chart-1 text-white dark:text-background",
  done: "bg-chart-2 text-white dark:text-background",
} as const;
const LATE = "bg-destructive text-white dark:text-background";

export default function GanttPage() {
  const { project } = useProject();
  const outline = useOutline(project.key);
  const [zoom, setZoom] = useState<Zoom>("week");
  const [hideDone, setHideDone] = useState(false);
  // The chart stretches to fill the space it has; the zoom sets the narrowest a day may be.
  const [frameWidth, setFrameWidth] = useState(0);
  const observer = useRef<ResizeObserver | null>(null);
  const frameRef = useCallback((node: HTMLDivElement | null) => {
    observer.current?.disconnect();
    if (!node) return;
    observer.current = new ResizeObserver(([entry]) => setFrameWidth(entry.contentRect.width));
    observer.current.observe(node);
  }, []);

  if (outline.isPending) {
    return (
      <div role="status" aria-busy="true" className="flex flex-col gap-3">
        <span className="sr-only">Loading the Gantt chart</span>
        <Skeleton className="h-8 w-72 max-w-full" />
        <Skeleton className="h-80 w-full rounded-lg" />
      </div>
    );
  }
  if (outline.error) return <ErrorState error={outline.error} onRetry={() => void outline.refetch()} />;
  const data = outline.data;
  const rows = buildRows(data, hideDone);
  const dated = rows.filter((r) => r.start && r.end);
  if (!dated.length) {
    // With "Hide done" on, everything that has dates may be done: offer the way back.
    return hideDone ? (
      <EmptyState
        icon={<ChartGanttIcon />}
        title="Everything with dates is done"
        action={
          <Button variant="outline" onClick={() => setHideDone(false)}>
            Show done tasks
          </Button>
        }
      >
        “Hide done” is on, and no open task has a start date or a due date.
      </EmptyState>
    ) : (
      <EmptyState
        icon={<ChartGanttIcon />}
        title="Nothing to draw yet"
        action={
          project.modules?.tasks !== false ? (
            <Button asChild variant="outline">
              <Link href={`/p/${project.key}/tasks`}>Open the Tasks tab</Link>
            </Button>
          ) : null
        }
      >
        The Gantt chart shows tasks that have a start date or a due date. Add dates on a task, or give a phase its dates
        on the Tasks tab.
      </EmptyState>
    );
  }
  const today = todayIso();
  const earliest = addDays(dated.reduce((min, r) => (r.start! < min ? r.start! : min), dated[0].start!), -3);
  const latest = addDays(dated.reduce((max, r) => (r.end! > max ? r.end! : max), dated[0].end!), 7);
  let first = earliest;
  let last = latest;
  if (daysBetween(earliest, latest) + 1 > MAX_DAYS) {
    // Too long to draw: keep a window of MAX_DAYS that has today a third of the way in,
    // moved as needed to stay inside the dates there are.
    const wanted = addDays(today, -Math.floor(MAX_DAYS / 3));
    const latestStart = addDays(latest, -(MAX_DAYS - 1));
    first = wanted < earliest ? earliest : wanted > latestStart ? latestStart : wanted;
    last = addDays(first, MAX_DAYS - 1);
  }
  const inWindow = (row: Row) => row.start! <= last && row.end! >= first;
  const outside = dated.filter((row) => row.task && !inWindow(row));
  const total = daysBetween(first, last) + 1;
  const left = frameWidth && frameWidth < 640 ? 150 : LEFT;
  const width = Math.min(80, Math.max(ZOOMS[zoom].width, frameWidth ? (frameWidth - left - 2) / total : 0));
  const x = (day: string) => daysBetween(first, day) * width;
  const days = Array.from({ length: total }, (_, i) => addDays(first, i));
  const months: { label: string; start: number; span: number }[] = [];
  days.forEach((day, i) => {
    const label = monthFormat.format(new Date(`${day}T00:00:00Z`));
    const current = months[months.length - 1];
    if (current && current.label === label) current.span += 1;
    else months.push({ label, start: i, span: 1 });
  });
  const rowIndex = new Map(rows.map((row, i) => [row.id, i]));
  const height = rows.length * ROW;
  const arrows = data.dependencies
    .map((link) => {
      const from = rows[rowIndex.get(link.predecessor_id) ?? -1];
      const to = rows[rowIndex.get(link.successor_id) ?? -1];
      if (!from?.end || !to?.start) return null;
      if (from.end < first || from.end > last || to.start < first || to.start > last) return null;
      const x1 = x(from.end) + width;
      const y1 = rowIndex.get(from.id)! * ROW + ROW / 2;
      const x2 = x(to.start);
      const y2 = rowIndex.get(to.id)! * ROW + ROW / 2;
      const mid = Math.max(x1 + 8, x2 - 8);
      return { id: `${from.id}-${to.id}`, late: to.start < from.end, d: `M ${x1} ${y1} H ${mid} V ${y2} H ${x2}`, x2, y2 };
    })
    .filter((a) => a !== null);

  return (
    <div className="flex min-w-0 flex-col gap-3">
      <div className="flex flex-wrap items-center gap-x-4 gap-y-2 text-sm">
        <div role="group" aria-label="Zoom" className="inline-flex items-center gap-0.5 rounded-lg bg-muted p-[3px]">
          {(Object.keys(ZOOMS) as Zoom[]).map((key) => (
            <Button
              key={key}
              size="sm"
              variant="ghost"
              aria-pressed={zoom === key}
              className={cn("h-7 px-3", zoom === key ? "bg-background shadow-xs hover:bg-background dark:bg-input/50 dark:hover:bg-input/50" : "text-muted-foreground hover:bg-transparent hover:text-foreground dark:hover:bg-transparent")}
              onClick={() => setZoom(key)}
            >
              {ZOOMS[key].label}
            </Button>
          ))}
        </div>
        <SwitchField label="Hide done" checked={hideDone} onCheckedChange={setHideDone} className="items-center" />
        <ul aria-label="What the colours mean" className="flex flex-wrap items-center gap-x-3 gap-y-1 text-xs text-muted-foreground sm:ml-auto">
          <Legend className="bg-chart-3" label="To do" />
          <Legend className="bg-chart-1" label="In progress" />
          <Legend className="bg-chart-2" label="Done" />
          <Legend className="bg-destructive" label="Overdue" />
          <li className="flex items-center gap-1.5">
            <span aria-hidden className="inline-block h-3 w-0.5 bg-destructive" /> Today
          </li>
        </ul>
      </div>
      {data.truncated ? <Alert variant="warning">This project is large: the first 500 tasks are shown.</Alert> : null}
      {first !== earliest || last !== latest ? (
        <Alert variant="warning">
          The chart shows {formatDueDate(first)} to {formatDueDate(last)}.
          {outside.length
            ? ` Not drawn because their dates are outside it: ${outside
                .slice(0, 10)
                .map((row) => row.task!.key)
                .join(", ")}${outside.length > 10 ? ` and ${outside.length - 10} more` : ""}.`
            : ""}
        </Alert>
      ) : null}
      <div ref={frameRef} className="overflow-auto rounded-lg border bg-card" style={{ maxHeight: "70vh" }}>
        <div className="relative" style={{ width: left + total * width, minWidth: "100%" }}>
          <div className="sticky top-0 z-20 flex bg-card" style={{ height: 48 }}>
            <div className="sticky left-0 z-30 flex shrink-0 items-end border-b border-r bg-card px-3 pb-1 text-xs font-medium text-muted-foreground" style={{ width: left }}>
              Phase, task list and task
            </div>
            <div className="relative border-b" style={{ width: total * width }}>
              {months.map((month) => (
                <div key={month.label} className="absolute top-0 truncate border-l px-1 text-xs font-medium" style={{ left: month.start * width, width: month.span * width, height: 24, lineHeight: "24px" }}>
                  {month.span * width > 50 ? month.label : ""}
                </div>
              ))}
              {days.map((day, i) => {
                const date = new Date(`${day}T00:00:00Z`);
                const monday = date.getUTCDay() === 1;
                const show = zoom === "day" || (zoom === "week" && monday);
                if (!show) return null;
                return (
                  <div key={day} className="absolute border-l text-center text-[10px] text-muted-foreground" style={{ left: i * width, top: 24, width: zoom === "day" ? width : width * 7, height: 24, lineHeight: "24px" }}>
                    {date.getUTCDate()}
                  </div>
                );
              })}
            </div>
          </div>
          <div className="relative flex" style={{ height }}>
            <div className="sticky left-0 z-10 shrink-0 border-r bg-card" style={{ width: left }}>
              {rows.map((row) => (
                <div
                  key={row.id}
                  className={cn(
                    "flex items-center truncate border-b px-3 text-sm",
                    row.kind === "phase" && "bg-muted/70 font-semibold",
                    row.kind === "list" && "bg-muted/30 pl-6 font-medium",
                    row.kind === "task" && "pl-9",
                    row.kind === "sub" && "pl-14 text-muted-foreground",
                  )}
                  style={{ height: ROW }}
                  title={row.label}
                >
                  {row.href ? (
                    <Link href={row.href} className="truncate rounded-sm outline-none hover:underline focus-visible:ring-[3px] focus-visible:ring-ring/50">
                      {row.label}
                    </Link>
                  ) : (
                    <span className="truncate">{row.label}</span>
                  )}
                </div>
              ))}
            </div>
            <div className="relative" style={{ width: total * width, height }}>
              {days.map((day, i) => {
                const weekday = new Date(`${day}T00:00:00Z`).getUTCDay();
                return weekday === 0 || weekday === 6 ? (
                  <div key={day} className="absolute top-0 bg-muted/40" style={{ left: i * width, width, height }} />
                ) : null;
              })}
              {rows.map((row, i) => (
                <div key={row.id} className={cn("absolute left-0 right-0 border-b", row.kind === "phase" && "bg-muted/30")} style={{ top: i * ROW, height: ROW }} />
              ))}
              {rows.map((row, i) => {
                if (!row.start || !row.end || !inWindow(row)) return null;
                // A bar that runs past the window is cut at its edge.
                const from = row.start < first ? first : row.start;
                const to = row.end > last ? last : row.end;
                const left = x(from);
                const span = Math.max(width, (daysBetween(from, to) + 1) * width);
                const title = `${row.label}: ${formatDueDate(row.start)} to ${formatDueDate(row.end)} (${row.percent}% complete)`;
                if (row.kind === "phase" || row.kind === "list") {
                  return (
                    <div key={row.id} title={title} className={cn("absolute overflow-hidden rounded-sm", row.kind === "phase" ? "bg-foreground/75" : "bg-muted-foreground/50")} style={{ left, width: span, top: i * ROW + (row.kind === "phase" ? 10 : 13), height: row.kind === "phase" ? 12 : 8 }}>
                      <div className="h-full bg-chart-2" style={{ width: `${row.percent}%` }} />
                    </div>
                  );
                }
                const task = row.task!;
                const late = isOverdue(task.due_date, task.status.category);
                return (
                  <Link
                    key={row.id}
                    href={row.href!}
                    title={`${title} · ${task.status.name}${task.assignee ? ` · ${task.assignee.display_name}` : ""}`}
                    className={cn("absolute flex items-center overflow-hidden rounded text-[11px] font-medium outline-none hover:ring-2 hover:ring-ring focus-visible:ring-2 focus-visible:ring-ring focus-visible:ring-offset-1 focus-visible:ring-offset-card", late ? LATE : BAR[task.status.category], row.kind === "sub" && "opacity-80")}
                    style={{ left, width: span, top: i * ROW + (row.kind === "sub" ? 9 : 6), height: row.kind === "sub" ? 16 : 22 }}
                  >
                    <span className="truncate px-1.5">{span > 70 ? (task.assignee?.display_name ?? task.title) : ""}</span>
                  </Link>
                );
              })}
              <svg className="pointer-events-none absolute left-0 top-0" width={total * width} height={height} aria-hidden>
                <defs>
                  <marker id="gantt-arrow" markerWidth="7" markerHeight="7" refX="6" refY="3.5" orient="auto">
                    <path d="M0,0 L7,3.5 L0,7 z" className="fill-muted-foreground" />
                  </marker>
                  <marker id="gantt-arrow-late" markerWidth="7" markerHeight="7" refX="6" refY="3.5" orient="auto">
                    <path d="M0,0 L7,3.5 L0,7 z" className="fill-destructive" />
                  </marker>
                </defs>
                {arrows.map((arrow) => (
                  <path key={arrow.id} d={arrow.d} fill="none" strokeWidth={1.5} className={arrow.late ? "stroke-destructive" : "stroke-muted-foreground"} markerEnd={`url(#${arrow.late ? "gantt-arrow-late" : "gantt-arrow"})`} />
                ))}
              </svg>
              {today >= first && today <= last ? (
                <div className="absolute top-0 w-0.5 bg-destructive" style={{ left: x(today) + width / 2, height }} title="Today" />
              ) : null}
            </div>
          </div>
        </div>
      </div>
      <p className="text-sm text-muted-foreground">
        {data.dependencies.length} link{data.dependencies.length === 1 ? "" : "s"} between tasks. An arrow points from a
        task to the one that waits for it; a red arrow means the waiting task starts before the other ends. Open a task
        to change its dates or links.
      </p>
    </div>
  );
}

function Legend({ className, label }: { className: string; label: string }) {
  return (
    <li className="flex items-center gap-1.5">
      <span aria-hidden className={cn("inline-block h-3 w-5 rounded-sm", className)} /> {label}
    </li>
  );
}
