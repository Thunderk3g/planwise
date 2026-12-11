"use client";

/** The signed-in person's week: hours per task per day. Typing in a cell saves that day's total. */
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import Link from "next/link";
import { useState } from "react";

import { IssueLink } from "@/components/issue/bits";
import { EmptyState, ErrorState, Loading, PageHeader } from "@/components/page";
import { Alert } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { apiGet, apiPut, errorText } from "@/lib/api";
import { addDays, formatDueDate, todayIso } from "@/lib/format";
import type { Timesheet } from "@/lib/types";
import { cn } from "@/lib/utils";

const WEEKDAY = new Intl.DateTimeFormat("en-GB", { weekday: "short", timeZone: "UTC" });

export default function TimesheetPage() {
  const queryClient = useQueryClient();
  const today = todayIso();
  const [day, setDay] = useState(today);
  const key = ["timesheet", day];
  const sheet = useQuery({ queryKey: key, queryFn: () => apiGet<Timesheet>(`/timesheet?week=${day}`) });
  const [error, setError] = useState<string | null>(null);
  const save = useMutation({
    mutationFn: (cell: { issueKey: string; date: string; hours: number }) =>
      apiPut(`/issues/${cell.issueKey}/time-logs/day`, { log_date: cell.date, hours: cell.hours }),
    onMutate: () => setError(null),
    onError: (err) => setError(errorText(err)),
    onSettled: () => {
      void queryClient.invalidateQueries({ queryKey: ["timesheet"] });
      void queryClient.invalidateQueries({ queryKey: ["home"] });
    },
  });

  return (
    <>
      <PageHeader
        title="Timesheet"
        description="Your hours for the week, by task. Type a number in a cell to log time for that day."
        actions={
          <Link href="/approvals" className="text-sm underline">
            Approvals
          </Link>
        }
      />
      <div className="mb-3 flex flex-wrap items-center gap-2">
        <Button variant="outline" size="sm" aria-label="Previous week" onClick={() => setDay(addDays(day, -7))}>
          ←
        </Button>
        <h2 className="min-w-44 text-center text-base font-semibold sm:min-w-56 sm:text-lg" aria-live="polite">
          {sheet.data ? `${formatDueDate(sheet.data.days[0], false)} – ${formatDueDate(sheet.data.days[6])}` : "…"}
        </h2>
        <Button variant="outline" size="sm" aria-label="Next week" onClick={() => setDay(addDays(day, 7))}>
          →
        </Button>
        <Button variant="ghost" size="sm" onClick={() => setDay(today)}>
          This week
        </Button>
        {sheet.data ? <span className="ml-auto text-sm">Week total: <strong className="tabular-nums">{sheet.data.total} h</strong></span> : null}
      </div>
      {error ? <Alert variant="destructive" className="mb-3">{error}</Alert> : null}
      {sheet.isPending ? (
        <Loading />
      ) : sheet.error ? (
        <ErrorState error={sheet.error} />
      ) : sheet.data.rows.length === 0 ? (
        <EmptyState title="No tasks to log time on">Tasks assigned to you, and tasks you logged time on this week, appear here.</EmptyState>
      ) : (
        <div className="overflow-x-auto rounded-lg border bg-card">
          <table className="w-full text-left text-sm">
            <thead className="bg-muted/50 text-muted-foreground">
              <tr>
                <th scope="col" className="sticky left-0 z-10 min-w-44 bg-muted px-3 py-2 font-medium sm:min-w-56">Task</th>
                {sheet.data.days.map((d) => (
                  <th key={d} scope="col" className={cn("w-16 px-1 py-2 text-center font-medium sm:w-20", d === today && "text-foreground")}>
                    {WEEKDAY.format(new Date(`${d}T00:00:00Z`))}
                    <div className="text-xs font-normal">{formatDueDate(d, false)}</div>
                  </th>
                ))}
                <th scope="col" className="w-20 px-3 py-2 text-right font-medium">Total</th>
              </tr>
            </thead>
            <tbody>
              {sheet.data.rows.map((row) => (
                <tr key={row.issue.id} className="border-t">
                  <td className="sticky left-0 z-10 min-w-44 bg-card px-3 py-2 sm:min-w-56">
                    <IssueLink issueKey={row.issue.key} className="font-mono text-xs text-muted-foreground" />{" "}
                    <IssueLink issueKey={row.issue.key} className="font-medium">
                      {row.issue.title}
                    </IssueLink>
                    <div className="text-xs text-muted-foreground">{row.issue.project.name}</div>
                  </td>
                  {sheet.data.days.map((d) => {
                    const cell = row.cells[d];
                    const locked = cell?.approval === "approved" || !row.can_log || d > today;
                    return (
                      <td key={d} className="px-1 py-1 text-center">
                        <input
                          key={`${row.issue.id}-${d}-${cell?.hours ?? 0}`}
                          type="number"
                          min={0}
                          max={24}
                          step={0.25}
                          defaultValue={cell?.hours || ""}
                          disabled={locked}
                          aria-label={`Hours on ${row.issue.key} for ${formatDueDate(d)}`}
                          title={cell?.approval === "approved" ? "Approved" : cell?.approval === "rejected" ? "Rejected: not counted in the totals. Change it and it goes back for approval" : undefined}
                          className={cn(
                            "h-9 w-14 rounded-md border border-input bg-card px-1 text-center sm:w-16 tabular-nums focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring disabled:opacity-60",
                            cell?.approval === "approved" && "border-green-600/60 bg-green-50 dark:bg-green-950",
                            cell?.approval === "rejected" && "border-danger bg-danger/10",
                          )}
                          onBlur={(e) => {
                            const next = e.target.value === "" ? 0 : Number(e.target.value);
                            if (Number.isNaN(next) || next === (cell?.hours ?? 0)) return;
                            save.mutate({ issueKey: row.issue.key, date: d, hours: next });
                          }}
                        />
                      </td>
                    );
                  })}
                  <td className="px-3 py-2 text-right font-medium tabular-nums">{row.total || ""}</td>
                </tr>
              ))}
            </tbody>
            <tfoot className="border-t bg-muted/30 font-medium">
              <tr>
                <th scope="row" className="sticky left-0 z-10 bg-muted px-3 py-2 text-left">Day total</th>
                {sheet.data.days.map((d) => (
                  <td key={d} className={cn("px-1 py-2 text-center tabular-nums", sheet.data.day_totals[d] > 8 && "text-danger")}>
                    {sheet.data.day_totals[d] || ""}
                  </td>
                ))}
                <td className="px-3 py-2 text-right tabular-nums">{sheet.data.total}</td>
              </tr>
            </tfoot>
          </table>
        </div>
      )}
      <p className="mt-3 text-sm text-muted-foreground">
        Green cells are approved and can no longer be changed. Red cells were rejected. A day total above 8 hours is shown in red.
      </p>
    </>
  );
}
