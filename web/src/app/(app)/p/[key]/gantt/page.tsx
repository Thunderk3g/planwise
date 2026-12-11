"use client";

/**
 * A read-only Gantt chart: one row per phase, task list, task and sub-task, a bar from start
 * to due date coloured by status, a line for today and arrows for "waits for" links.
 * Dates are changed on the task page.
 */
import Link from "next/link";
import { useCallback, useRef, useState } from "react";

import { EmptyState, ErrorState, Loading } from "@/components/page";
import { useProject } from "@/components/project/context";
import { useOutline } from "@/components/project/planning";
import { Button } from "@/components/ui/button";
import { addDays, formatDueDate, todayIso } from "@/lib/format";
import { isOverdue } from "@/lib/issues";
import type { Issue, Outline } from "@/lib/types";
import { cn } from "@/lib/utils";

const ZOOMS = { day: { label: "Days", width: 30 }, week: { label: "Weeks", width: 14 }, month: { label: "Months", width: 5 } } as const;
type Zoom = keyof typeof ZOOMS;
const ROW = 34;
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

const BAR = { todo: "bg-slate-400", in_progress: "bg-blue-500", done: "bg-green-600" } as const;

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

  if (outline.isPending) return <Loading />;
  if (outline.error) return <ErrorState error={outline.error} />;
  const data = outline.data;
  const rows = buildRows(data, hideDone);
  const dated = rows.filter((r) => r.start && r.end);
  if (!dated.length) {
    return (
      <EmptyState title="Nothing to draw yet">
        The Gantt chart shows tasks that have a start date or a due date. Add dates on a task, or give a phase its dates
        on the Tasks tab.
      </EmptyState>
    );
  }
  const today = todayIso();
  const first = addDays(dated.reduce((min, r) => (r.start! < min ? r.start! : min), dated[0].start!), -3);
  const last = addDays(dated.reduce((max, r) => (r.end! > max ? r.end! : max), dated[0].end!), 7);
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
      const x1 = x(from.end) + width;
      const y1 = rowIndex.get(from.id)! * ROW + ROW / 2;
      const x2 = x(to.start);
      const y2 = rowIndex.get(to.id)! * ROW + ROW / 2;
      const mid = Math.max(x1 + 8, x2 - 8);
      return { id: `${from.id}-${to.id}`, late: to.start < from.end, d: `M ${x1} ${y1} H ${mid} V ${y2} H ${x2}`, x2, y2 };
    })
    .filter((a) => a !== null);

  return (
    <div className="flex flex-col gap-3">
      <div className="flex flex-wrap items-center gap-2 text-sm">
        <div role="group" aria-label="Zoom" className="flex gap-1">
          {(Object.keys(ZOOMS) as Zoom[]).map((key) => (
            <Button key={key} size="sm" variant={zoom === key ? "default" : "outline"} aria-pressed={zoom === key} onClick={() => setZoom(key)}>
              {ZOOMS[key].label}
            </Button>
          ))}
        </div>
        <label className="flex items-center gap-2">
          <input type="checkbox" checked={hideDone} onChange={(e) => setHideDone(e.target.checked)} /> Hide done
        </label>
        <span className="ml-auto flex flex-wrap items-center gap-3 text-xs text-muted-foreground">
          <Legend className="bg-slate-400" label="To do" />
          <Legend className="bg-blue-500" label="In progress" />
          <Legend className="bg-green-600" label="Done" />
          <Legend className="bg-red-500" label="Overdue" />
          <span className="flex items-center gap-1">
            <span className="inline-block h-3 w-0.5 bg-red-500" /> Today
          </span>
        </span>
      </div>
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
                    <Link href={row.href} className="truncate hover:underline">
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
                if (!row.start || !row.end) return null;
                const left = x(row.start);
                const span = Math.max(width, (daysBetween(row.start, row.end) + 1) * width);
                const title = `${row.label}: ${formatDueDate(row.start)} to ${formatDueDate(row.end)} (${row.percent}% complete)`;
                if (row.kind === "phase" || row.kind === "list") {
                  return (
                    <div key={row.id} title={title} className={cn("absolute overflow-hidden rounded-sm", row.kind === "phase" ? "bg-slate-700 dark:bg-slate-300" : "bg-slate-400")} style={{ left, width: span, top: i * ROW + (row.kind === "phase" ? 10 : 13), height: row.kind === "phase" ? 12 : 8 }}>
                      <div className="h-full bg-green-500" style={{ width: `${row.percent}%` }} />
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
                    className={cn("absolute flex items-center overflow-hidden rounded text-[11px] text-white hover:ring-2 hover:ring-ring", late ? "bg-red-500" : BAR[task.status.category], row.kind === "sub" && "opacity-80")}
                    style={{ left, width: span, top: i * ROW + (row.kind === "sub" ? 9 : 6), height: row.kind === "sub" ? 16 : 22 }}
                  >
                    <span className="truncate px-1.5">{span > 70 ? (task.assignee?.display_name ?? task.title) : ""}</span>
                  </Link>
                );
              })}
              <svg className="pointer-events-none absolute left-0 top-0" width={total * width} height={height} aria-hidden>
                <defs>
                  <marker id="gantt-arrow" markerWidth="7" markerHeight="7" refX="6" refY="3.5" orient="auto">
                    <path d="M0,0 L7,3.5 L0,7 z" className="fill-slate-500" />
                  </marker>
                  <marker id="gantt-arrow-late" markerWidth="7" markerHeight="7" refX="6" refY="3.5" orient="auto">
                    <path d="M0,0 L7,3.5 L0,7 z" className="fill-red-500" />
                  </marker>
                </defs>
                {arrows.map((arrow) => (
                  <path key={arrow.id} d={arrow.d} fill="none" strokeWidth={1.5} className={arrow.late ? "stroke-red-500" : "stroke-slate-500"} markerEnd={`url(#${arrow.late ? "gantt-arrow-late" : "gantt-arrow"})`} />
                ))}
              </svg>
              {today >= first && today <= last ? (
                <div className="absolute top-0 w-0.5 bg-red-500" style={{ left: x(today) + width / 2, height }} title="Today" />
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
    <span className="flex items-center gap-1">
      <span className={cn("inline-block h-3 w-5 rounded", className)} /> {label}
    </span>
  );
}
