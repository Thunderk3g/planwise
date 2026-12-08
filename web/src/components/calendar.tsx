"use client";

/** Items by due date, with the project's shared events and reminders (F-03): a month grid
 * on wide screens, an agenda list on phones (M16). */
import { useQuery } from "@tanstack/react-query";
import { useState, useSyncExternalStore } from "react";

import { EntryChip, EntryDialog, type CalendarEntry } from "@/components/calendar-events";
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

export function Calendar({ project, canAdd = false }: { project?: string; canAdd?: boolean }) {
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
  const eventParams = new URLSearchParams({ from, to });
  if (project) eventParams.set("project", project);
  const events = useQuery({
    queryKey: ["calendar-events", eventParams.toString()],
    queryFn: () => apiGet<CalendarEntry[]>(`/calendar/events?${eventParams}`),
  });
  const [open, setOpen] = useState<{ entry?: CalendarEntry; day?: string } | null>(null);
  const entriesByDay = new Map<string, CalendarEntry[]>();
  for (const entry of events.data ?? []) {
    entriesByDay.set(entry.on_date, [...(entriesByDay.get(entry.on_date) ?? []), entry]);
  }
  const entryList = (day: string) =>
    (entriesByDay.get(day) ?? []).map((entry) => (
      <EntryChip key={entry.id} entry={entry} showProject={!project} onOpen={() => setOpen({ entry })} />
    ));
  const byDay = new Map<string, Issue[]>();
  for (const issue of items.data ?? []) {
    if (!issue.due_date) continue;
    byDay.set(issue.due_date, [...(byDay.get(issue.due_date) ?? []), issue]);
  }
  const today = todayIso();
  const label = monthName.format(new Date(`${month}T00:00:00Z`));
  // Too much for one person on one day: three or more open items, or more than 8 planned hours.
  const overloaded = new Map<string, string[]>();
  for (const [day, list] of byDay) {
    const load = new Map<string, { name: string; count: number; hours: number }>();
    for (const issue of list) {
      if (!issue.assignee || issue.status.category === "done") continue;
      const entry = load.get(issue.assignee.id) ?? { name: issue.assignee.display_name, count: 0, hours: 0 };
      entry.count += 1;
      entry.hours += issue.estimate_hours ?? 0;
      load.set(issue.assignee.id, entry);
    }
    const names = [...load.values()].filter((entry) => entry.count >= 3 || entry.hours > 8).map((entry) => `${entry.name} (${entry.count} due${entry.hours ? `, ${entry.hours} h` : ""})`);
    if (names.length) overloaded.set(day, names);
  }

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
        {project && canAdd ? (
          <Button size="sm" onClick={() => setOpen({ day: month.slice(0, 7) === today.slice(0, 7) ? today : month })}>
            + Event or reminder
          </Button>
        ) : null}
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
        <div className="grid grid-cols-7 overflow-hidden rounded-lg border bg-card text-sm" role="grid" aria-label={label}>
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
                className={cn("group min-h-28 border-b border-r p-1", day.slice(0, 7) !== month.slice(0, 7) && "bg-muted/30 text-muted-foreground")}
              >
                <div className="mb-1 flex items-center justify-between">
                  <span className={cn("text-xs", day === today && "inline-block rounded-full bg-primary px-1.5 text-primary-foreground")}>
                    {Number(day.slice(8))}
                  </span>
                  {project && canAdd ? (
                    <button
                      type="button"
                      aria-label={`Add an event or reminder on ${formatDueDate(day)}`}
                      className="rounded px-1 text-xs text-muted-foreground opacity-0 hover:bg-accent focus:opacity-100 group-hover:opacity-100"
                      onClick={() => setOpen({ day })}
                    >
                      +
                    </button>
                  ) : null}
                </div>
                {overloaded.has(day) ? (
                  <div className="mb-1 truncate rounded bg-danger/10 px-1 text-xs font-medium text-danger" title={`Too much due on one day: ${overloaded.get(day)!.join("; ")}`}>
                    ⚠ {overloaded.get(day)!.join("; ")}
                  </div>
                ) : null}
                <ul className="flex flex-col gap-1">
                  {entryList(day)}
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
      ) : byDay.size === 0 && entriesByDay.size === 0 ? (
        <p className="text-muted-foreground">Nothing is due this month.</p>
      ) : (
        <ol className="flex flex-col gap-4">
          {[...new Set([...byDay.keys(), ...entriesByDay.keys()])]
            .sort((a, b) => a.localeCompare(b))
            .map((day) => [day, byDay.get(day) ?? []] as const)
            .map(([day, list]) => (
              <li key={day}>
                <h3 className={cn("mb-1 text-sm font-semibold", day < today && "text-danger")}>{formatDueDate(day)}</h3>
                {overloaded.has(day) ? <p className="mb-1 text-xs font-medium text-danger">⚠ Too much due for {overloaded.get(day)!.join("; ")}</p> : null}
                <ul className="flex flex-col gap-1">
                  {entryList(day)}
                  {list.map((issue) => (
                    <CalendarItem key={issue.id} issue={issue} />
                  ))}
                </ul>
              </li>
            ))}
        </ol>
      )}
      {open ? (
        <EntryDialog
          project={open.entry?.project.key ?? project ?? ""}
          entry={open.entry}
          day={open.day}
          onClose={() => setOpen(null)}
        />
      ) : null}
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
