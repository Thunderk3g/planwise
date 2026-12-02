"use client";

/** Items by due date: a month grid on wide screens, an agenda list on phones (M16). */
import { useQuery } from "@tanstack/react-query";
import { useState, useSyncExternalStore } from "react";

import { IssueLink, TypeIcon } from "@/components/issue/bits";
import { ErrorState, Loading } from "@/components/page";
import { Button } from "@/components/ui/button";
import { apiGet } from "@/lib/api";
import { addDays, formatDueDate, todayIso } from "@/lib/format";
import type { Issue } from "@/lib/types";
import { cn } from "@/lib/utils";

const WEEKDAYS = ["Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun"];
const monthName = new Intl.DateTimeFormat("en-GB", { month: "long", year: "numeric", timeZone: "UTC" });

function useWide() {
  return useSyncExternalStore(
    (notify) => {
      const query = window.matchMedia("(min-width: 768px)");
      query.addEventListener("change", notify);
      return () => query.removeEventListener("change", notify);
    },
    () => window.matchMedia("(min-width: 768px)").matches,
    () => true,
  );
}

function monthStart(day: string) {
  return `${day.slice(0, 7)}-01`;
}

function monthGrid(first: string) {
  const [y, m] = first.split("-").map(Number);
  const weekday = (new Date(Date.UTC(y, m - 1, 1)).getUTCDay() + 6) % 7; // Monday = 0
  const start = addDays(first, -weekday);
  return Array.from({ length: 42 }, (_, i) => addDays(start, i));
}

function shiftMonth(first: string, delta: number) {
  const [y, m] = first.split("-").map(Number);
  const date = new Date(Date.UTC(y, m - 1 + delta, 1));
  return date.toISOString().slice(0, 10);
}

export function Calendar({ project }: { project?: string }) {
  const wide = useWide();
  const [month, setMonth] = useState(() => monthStart(todayIso()));
  const [mine, setMine] = useState(false);
  const [hideDone, setHideDone] = useState(false);
  const [expanded, setExpanded] = useState<Set<string>>(new Set());
  const days = monthGrid(month);
  const from = wide ? days[0] : month;
  const to = wide ? days[41] : addDays(shiftMonth(month, 1), -1);
  const params = new URLSearchParams({ from, to });
  if (project) params.set("project", project);
  if (mine) params.set("assignee", "me");
  if (hideDone) params.set("open_only", "true");
  const items = useQuery({ queryKey: ["calendar", params.toString()], queryFn: () => apiGet<Issue[]>(`/calendar?${params}`) });
  const byDay = new Map<string, Issue[]>();
  for (const issue of items.data ?? []) {
    if (!issue.due_date) continue;
    byDay.set(issue.due_date, [...(byDay.get(issue.due_date) ?? []), issue]);
  }
  const today = todayIso();
  const label = monthName.format(new Date(`${month}T00:00:00Z`));

  return (
    <div className="flex flex-col gap-3">
      <div className="flex flex-wrap items-center gap-2">
        <Button variant="outline" size="sm" aria-label="Previous month" onClick={() => setMonth(shiftMonth(month, -1))}>
          ←
        </Button>
        <h2 className="min-w-40 text-center text-lg font-semibold" aria-live="polite">
          {label}
        </h2>
        <Button variant="outline" size="sm" aria-label="Next month" onClick={() => setMonth(shiftMonth(month, 1))}>
          →
        </Button>
        <Button variant="ghost" size="sm" onClick={() => setMonth(monthStart(today))}>
          Today
        </Button>
        <label className="ml-auto flex items-center gap-2 text-sm">
          <input type="checkbox" checked={mine} onChange={(e) => setMine(e.target.checked)} /> Only mine
        </label>
        <label className="flex items-center gap-2 text-sm">
          <input type="checkbox" checked={hideDone} onChange={(e) => setHideDone(e.target.checked)} /> Hide done
        </label>
      </div>
      {items.isPending ? (
        <Loading />
      ) : items.error ? (
        <ErrorState error={items.error} />
      ) : wide ? (
        <div className="grid grid-cols-7 overflow-hidden rounded-lg border text-sm" role="grid" aria-label={label}>
          {WEEKDAYS.map((d) => (
            <div key={d} role="columnheader" className="border-b bg-muted/50 px-2 py-1 text-xs font-medium text-muted-foreground">
              {d}
            </div>
          ))}
          {days.map((day) => {
            const list = byDay.get(day) ?? [];
            return (
              <div
                key={day}
                role="gridcell"
                aria-label={formatDueDate(day)}
                className={cn("min-h-28 border-b border-r p-1", day.slice(0, 7) !== month.slice(0, 7) && "bg-muted/30 text-muted-foreground")}
              >
                <div className={cn("mb-1 text-xs", day === today && "inline-block rounded-full bg-primary px-1.5 text-primary-foreground")}>
                  {Number(day.slice(8))}
                </div>
                <ul className="flex flex-col gap-1">
                  {(expanded.has(day) ? list : list.slice(0, 4)).map((issue) => (
                    <CalendarItem key={issue.id} issue={issue} />
                  ))}
                  {list.length > 4 && !expanded.has(day) ? (
                    <li>
                      <button
                        type="button"
                        className="text-xs text-muted-foreground underline"
                        onClick={() => setExpanded((prev) => new Set(prev).add(day))}
                      >
                        +{list.length - 4} more
                      </button>
                    </li>
                  ) : null}
                </ul>
              </div>
            );
          })}
        </div>
      ) : byDay.size === 0 ? (
        <p className="text-muted-foreground">Nothing is due this month.</p>
      ) : (
        <ol className="flex flex-col gap-4">
          {[...byDay.entries()]
            .sort(([a], [b]) => a.localeCompare(b))
            .map(([day, list]) => (
              <li key={day}>
                <h3 className={cn("mb-1 text-sm font-semibold", day < today && "text-danger")}>{formatDueDate(day)}</h3>
                <ul className="flex flex-col gap-1">
                  {list.map((issue) => (
                    <CalendarItem key={issue.id} issue={issue} />
                  ))}
                </ul>
              </li>
            ))}
        </ol>
      )}
    </div>
  );
}

function CalendarItem({ issue }: { issue: Issue }) {
  const done = issue.status.category === "done";
  return (
    <li className={cn("truncate rounded px-1 py-0.5 text-xs", done ? "bg-muted line-through text-muted-foreground" : "bg-accent")}>
      <TypeIcon type={issue.type} className="w-4" />
      <IssueLink issueKey={issue.key} className="font-medium" >
        {issue.key}
      </IssueLink>{" "}
      {issue.title}
    </li>
  );
}
