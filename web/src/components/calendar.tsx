"use client";

/** Items by due date, with the project's shared events and reminders (F-03): a month grid
 * on wide screens, an agenda list on phones (M16). Filters choose what shows (tasks, events,
 * reminders, one project); a day cell shows a few entries and "+N more" opens the whole day. */
import { useQuery } from "@tanstack/react-query";
import { CalendarDaysIcon, ChevronLeftIcon, ChevronRightIcon, PlusIcon, TriangleAlertIcon } from "lucide-react";
import { useEffect, useState, useSyncExternalStore } from "react";

import { EntryChip, EntryDialog, type CalendarEntry } from "@/components/calendar-events";
import { FilterBar } from "@/components/filter-bar";
import { FormActions, SwitchField } from "@/components/form";
import { IssueLink, TypeIcon } from "@/components/issue/bits";
import { Modal } from "@/components/modal";
import { EmptyState, ErrorState, ListSkeleton } from "@/components/page";
import { Alert } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { NativeSelect } from "@/components/ui/native-select";
import { Skeleton } from "@/components/ui/skeleton";
import { apiGet } from "@/lib/api";
import { CAPS, cutNote } from "@/lib/caps";
import { addDays, formatDueDate, todayIso } from "@/lib/format";
import type { Issue, Project } from "@/lib/types";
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

type Show = { tasks: boolean; events: boolean; reminders: boolean };
const SHOW_KEY = "planwise.calendar.show";
const ALL: Show = { tasks: true, events: true, reminders: true };
/** Entries a day cell shows before "+N more". */
const PER_DAY = 3;

/** What the calendar shows, kept in this browser so it stays as the person left it. */
function useShow(): [Show, (next: Show) => void] {
  const [show, setShow] = useState<Show>(ALL);
  useEffect(() => {
    try {
      const saved = JSON.parse(window.localStorage.getItem(SHOW_KEY) ?? "null") as Partial<Show> | null;
      // eslint-disable-next-line react-hooks/set-state-in-effect -- read once after mount, so the server render matches
      if (saved) setShow({ ...ALL, ...saved });
    } catch {
      // A broken saved value: keep showing everything.
    }
  }, []);
  const update = (next: Show) => {
    setShow(next);
    window.localStorage.setItem(SHOW_KEY, JSON.stringify(next));
  };
  return [show, update];
}

export function Calendar({ project, canAdd = false }: { project?: string; canAdd?: boolean }) {
  const wide = useWide();
  const [month, setMonth] = useState(() => monthStart(todayIso()));
  const [mine, setMine] = useState(false);
  const [hideDone, setHideDone] = useState(false);
  const [show, setShow] = useShow();
  const [chosenProject, setChosenProject] = useState("");
  const [dayOpen, setDayOpen] = useState<string | null>(null);
  const scope = project ?? (chosenProject || undefined);
  const projects = useQuery({
    queryKey: ["projects", { archived: false }],
    queryFn: () => apiGet<Project[]>("/projects"),
    staleTime: 60_000,
    enabled: !project,
  });
  const days = monthGrid(month);
  const from = wide ? days[0] : month;
  const to = wide ? days[41] : addDays(shiftMonth(month, 1), -1);
  const params = new URLSearchParams({ from, to });
  if (scope) params.set("project", scope);
  if (mine) params.set("assignee", "me");
  if (hideDone) params.set("open_only", "true");
  const items = useQuery({
    queryKey: ["calendar", params.toString()],
    queryFn: () => apiGet<Issue[]>(`/calendar?${params}`),
    enabled: show.tasks,
  });
  const eventParams = new URLSearchParams({ from, to });
  if (scope) eventParams.set("project", scope);
  const events = useQuery({
    queryKey: ["calendar-events", eventParams.toString()],
    queryFn: () => apiGet<CalendarEntry[]>(`/calendar/events?${eventParams}`),
    enabled: show.events || show.reminders,
  });
  const [open, setOpen] = useState<{ entry?: CalendarEntry; day?: string } | null>(null);
  const allEntries = events.data ?? [];
  const counts = {
    tasks: (items.data ?? []).filter((issue) => issue.due_date).length,
    events: allEntries.filter((entry) => entry.kind === "event").length,
    reminders: allEntries.filter((entry) => entry.kind === "reminder").length,
  };
  const entriesByDay = new Map<string, CalendarEntry[]>();
  for (const entry of allEntries) {
    if (entry.kind === "event" ? !show.events : !show.reminders) continue;
    entriesByDay.set(entry.on_date, [...(entriesByDay.get(entry.on_date) ?? []), entry]);
  }
  const byDay = new Map<string, Issue[]>();
  if (show.tasks) {
    for (const issue of items.data ?? []) {
      if (!issue.due_date) continue;
      byDay.set(issue.due_date, [...(byDay.get(issue.due_date) ?? []), issue]);
    }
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
  const showProject = !scope;
  const dayRows = (day: string, limit?: number) => {
    const rows = [
      ...(entriesByDay.get(day) ?? []).map((entry) => (
        <EntryChip key={entry.id} entry={entry} showProject={showProject} onOpen={() => setOpen({ entry })} />
      )),
      ...(byDay.get(day) ?? []).map((issue) => <CalendarItem key={issue.id} issue={issue} showProject={showProject} />),
    ];
    return limit === undefined ? { shown: rows, hidden: 0 } : { shown: rows.slice(0, limit), hidden: Math.max(0, rows.length - limit) };
  };
  const loading = (show.tasks && items.isPending) || ((show.events || show.reminders) && events.isPending);
  const error = items.error ?? events.error;
  const nothing = !show.tasks && !show.events && !show.reminders;
  const cut = show.tasks ? cutNote(items.data?.length ?? 0, CAPS.calendar, "tasks", "Later days of the month may be missing some: choose one project or Only my tasks.") : null;

  const canAddHere = !!project && canAdd;
  const filtered = mine || hideDone || !!chosenProject || !show.tasks || !show.events || !show.reminders;
  const clearFilters = () => {
    setMine(false);
    setHideDone(false);
    setChosenProject("");
    setShow(ALL);
  };

  return (
    <div className="flex min-w-0 flex-col gap-3">
      <div className="flex flex-wrap items-center gap-x-2 gap-y-3">
        <div className="flex items-center gap-1">
          <Button variant="outline" size="icon-sm" aria-label="Previous month" title="Previous month" onClick={() => setMonth(shiftMonth(month, -1))}>
            <ChevronLeftIcon aria-hidden />
          </Button>
          <h2 className="min-w-36 text-center text-lg leading-tight font-semibold sm:min-w-40" aria-live="polite">
            {label}
          </h2>
          <Button variant="outline" size="icon-sm" aria-label="Next month" title="Next month" onClick={() => setMonth(shiftMonth(month, 1))}>
            <ChevronRightIcon aria-hidden />
          </Button>
        </div>
        <Button variant="ghost" size="sm" onClick={() => setMonth(monthStart(today))}>
          Today
        </Button>
        {canAddHere ? (
          <Button className="ml-auto" onClick={() => setOpen({ day: month.slice(0, 7) === today.slice(0, 7) ? today : month })}>
            <PlusIcon aria-hidden />
            Add event or reminder
          </Button>
        ) : null}
      </div>
      <FilterBar label="Choose what the calendar shows" active={filtered} onClear={clearFilters} className="mb-0 rounded-lg border bg-card px-3 py-2.5">
        <div role="group" aria-label="Show on the calendar" className="flex flex-wrap items-center gap-1.5">
          <span className="mr-1 text-sm text-muted-foreground">Show</span>
          <ShowToggle on={show.tasks} dot="bg-info" count={show.tasks ? counts.tasks : undefined} onToggle={() => setShow({ ...show, tasks: !show.tasks })}>
            Tasks
          </ShowToggle>
          <ShowToggle on={show.events} dot="bg-primary" count={show.events ? counts.events : undefined} onToggle={() => setShow({ ...show, events: !show.events })}>
            Events
          </ShowToggle>
          <ShowToggle on={show.reminders} dot="bg-warning" count={show.reminders ? counts.reminders : undefined} onToggle={() => setShow({ ...show, reminders: !show.reminders })}>
            Reminders
          </ShowToggle>
        </div>
        {!project ? (
          <NativeSelect
            aria-label="Project"
            size="sm"
            wrapperClassName="w-full sm:w-auto sm:min-w-44"
            value={chosenProject}
            onChange={(e) => setChosenProject(e.target.value)}
          >
            <option value="">All projects</option>
            {(projects.data ?? []).map((p) => (
              <option key={p.key} value={p.key}>
                {p.name}
              </option>
            ))}
          </NativeSelect>
        ) : null}
        <SwitchField label="Only my tasks" checked={mine} disabled={!show.tasks} onCheckedChange={setMine} className="items-center" />
        <SwitchField label="Hide done" checked={hideDone} disabled={!show.tasks} onCheckedChange={setHideDone} className="items-center" />
      </FilterBar>
      {cut ? (
        <p className="text-sm text-muted-foreground" role="status">
          {cut}
        </p>
      ) : null}
      {nothing ? (
        <EmptyState compact icon={<CalendarDaysIcon />} title="Nothing is switched on">
          Choose Tasks, Events or Reminders above to see them here.
        </EmptyState>
      ) : loading ? (
        wide ? (
          <div role="status" aria-busy="true">
            <span className="sr-only">Loading the calendar</span>
            <Skeleton className="h-[36rem] w-full rounded-lg" />
          </div>
        ) : (
          <ListSkeleton rows={5} />
        )
      ) : error ? (
        <ErrorState
          error={error}
          onRetry={() => {
            if (items.error) void items.refetch();
            if (events.error) void events.refetch();
          }}
        />
      ) : wide ? (
        <div className="grid grid-cols-7 overflow-hidden rounded-lg border bg-card text-sm shadow-xs" role="grid" aria-label={label}>
          {WEEKDAYS.map((d) => (
            <div key={d} role="columnheader" className="border-b bg-muted/60 px-2 py-1.5 text-xs font-semibold text-muted-foreground">
              {d}
            </div>
          ))}
          {days.map((day) => {
            const { shown, hidden } = dayRows(day, PER_DAY);
            const outside = day.slice(0, 7) !== month.slice(0, 7);
            return (
              <div
                key={day}
                role="gridcell"
                aria-label={formatDueDate(day)}
                className={cn(
                  "group flex min-h-32 min-w-0 flex-col border-r border-b p-1.5",
                  outside && "bg-muted/30 text-muted-foreground",
                  day === today && "bg-selected/40",
                )}
              >
                <div className="mb-1 flex items-center gap-1">
                  <span
                    className={cn(
                      "inline-flex size-6 items-center justify-center rounded-full text-xs tabular-nums",
                      day === today && "bg-primary font-semibold text-primary-foreground",
                    )}
                  >
                    {Number(day.slice(8))}
                  </span>
                  {overloaded.has(day) ? (
                    <button
                      type="button"
                      onClick={() => setDayOpen(day)}
                      title={`Too much due on one day: ${overloaded.get(day)!.join("; ")}`}
                      aria-label={`Too much due on ${formatDueDate(day)}: ${overloaded.get(day)!.join("; ")}`}
                      className="inline-flex items-center gap-0.5 rounded-full bg-destructive/10 px-1.5 text-[11px] leading-5 font-semibold text-destructive outline-none hover:bg-destructive/20 focus-visible:ring-[3px] focus-visible:ring-ring/50"
                    >
                      <TriangleAlertIcon aria-hidden className="size-3" />
                      {overloaded.get(day)!.length}
                    </button>
                  ) : null}
                  {canAddHere ? (
                    <button
                      type="button"
                      aria-label={`Add an event or reminder on ${formatDueDate(day)}`}
                      title="Add an event or reminder"
                      className="ml-auto inline-flex size-6 items-center justify-center rounded-md text-muted-foreground opacity-0 outline-none group-hover:opacity-100 hover:bg-accent hover:text-foreground focus-visible:opacity-100 focus-visible:ring-[3px] focus-visible:ring-ring/50"
                      onClick={() => setOpen({ day })}
                    >
                      <PlusIcon aria-hidden className="size-4" />
                    </button>
                  ) : null}
                </div>
                <ul className="flex flex-col gap-0.5">{shown}</ul>
                {hidden ? (
                  <button
                    type="button"
                    className="mt-auto self-start rounded-md px-1.5 py-0.5 text-xs font-medium text-muted-foreground outline-none hover:bg-accent hover:text-foreground focus-visible:ring-[3px] focus-visible:ring-ring/50"
                    onClick={() => setDayOpen(day)}
                  >
                    +{hidden} more
                  </button>
                ) : null}
              </div>
            );
          })}
        </div>
      ) : byDay.size === 0 && entriesByDay.size === 0 ? (
        <EmptyState compact icon={<CalendarDaysIcon />} title="Nothing this month">
          {filtered ? "Nothing matches what you chose to show. Clear the filters, or look at another month." : canAddHere ? "No task is due and no event or reminder is set. Add one above, or look at another month." : "No task is due and no event or reminder is set. Look at another month."}
        </EmptyState>
      ) : (
        <ol className="flex flex-col gap-4">
          {[...new Set([...byDay.keys(), ...entriesByDay.keys()])]
            .sort((a, b) => a.localeCompare(b))
            .map((day) => (
              <li key={day} className="min-w-0">
                <h3 className={cn("mb-1 text-sm font-semibold", day < today && "text-muted-foreground", day === today && "text-primary")}>
                  {formatDueDate(day)}
                  {day === today ? " · Today" : ""}
                </h3>
                {overloaded.has(day) ? (
                  <p className="mb-1 flex items-start gap-1 text-xs font-medium text-destructive">
                    <TriangleAlertIcon aria-hidden className="mt-0.5 size-3 shrink-0" />
                    <span>Too much due for {overloaded.get(day)!.join("; ")}</span>
                  </p>
                ) : null}
                <ul className="flex flex-col gap-0.5 rounded-lg border bg-card p-1.5 [&_a]:py-1.5 [&_button]:py-1.5">{dayRows(day).shown}</ul>
              </li>
            ))}
        </ol>
      )}
      {dayOpen ? (
        <Modal open onClose={() => setDayOpen(null)} title={formatDueDate(dayOpen)} description={dayOpen === today ? "Today" : undefined}>
          <div className="flex min-w-0 flex-col gap-4">
            {overloaded.has(dayOpen) ? (
              <Alert variant="warning">Too much due for {overloaded.get(dayOpen)!.join("; ")}</Alert>
            ) : null}
            <ul className="flex max-h-[60vh] flex-col gap-1 overflow-y-auto text-sm [&_a]:py-1 [&_button]:py-1">{dayRows(dayOpen).shown}</ul>
            <FormActions>
              {canAddHere ? (
                <Button
                  variant="outline"
                  onClick={() => {
                    setOpen({ day: dayOpen });
                    setDayOpen(null);
                  }}
                >
                  <PlusIcon aria-hidden />
                  Add event or reminder
                </Button>
              ) : null}
              <Button onClick={() => setDayOpen(null)}>Close</Button>
            </FormActions>
          </div>
        </Modal>
      ) : null}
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

/** One of "Tasks / Events / Reminders": a pressed button shows that kind, with its colour and how many there are. */
function ShowToggle({
  on,
  dot,
  count,
  onToggle,
  children,
}: {
  on: boolean;
  dot: string;
  count?: number;
  onToggle: () => void;
  children: React.ReactNode;
}) {
  return (
    <Button
      variant={on ? "secondary" : "outline"}
      size="sm"
      aria-pressed={on}
      onClick={onToggle}
      className={cn("rounded-full", on ? "border border-primary/40 bg-selected text-selected-foreground hover:bg-selected" : "font-normal text-muted-foreground")}
    >
      <span aria-hidden className={cn("size-2 rounded-full", on ? dot : "bg-muted-foreground/40")} />
      {children}
      {count !== undefined ? <span className="text-xs tabular-nums opacity-70">{count}</span> : null}
    </Button>
  );
}

function CalendarItem({ issue, showProject }: { issue: Issue; showProject: boolean }) {
  const done = issue.status.category === "done";
  return (
    <li className="min-w-0">
      <IssueLink
        issueKey={issue.key}
        className={cn(
          "flex min-w-0 items-center gap-1 rounded-md px-1 py-0.5 text-xs outline-none hover:bg-accent hover:no-underline focus-visible:ring-[3px] focus-visible:ring-ring/50",
          done && "text-muted-foreground",
        )}
      >
        <TypeIcon type={issue.type} className="w-4" />
        <span className={cn("truncate", done && "line-through")} title={`${issue.key} ${issue.title}`}>
          {issue.title}
          {showProject ? <span className="text-muted-foreground"> · {issue.key}</span> : null}
        </span>
      </IssueLink>
    </li>
  );
}
