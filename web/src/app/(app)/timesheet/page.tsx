"use client";

/** The signed-in person's week: hours per task per day. Typing in a cell saves that day's total. */
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { ChevronLeftIcon, ChevronRightIcon, ClockIcon } from "lucide-react";
import Link from "next/link";
import { useState } from "react";

import { TableCard } from "@/components/data-table";
import { IssueLink } from "@/components/issue/bits";
import { EmptyState, ErrorState, PageHeader, TableSkeleton } from "@/components/page";
import { Alert } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Table, TableBody, TableCaption, TableCell, TableFooter, TableHead, TableHeader, TableRow } from "@/components/ui/table";
import { apiGet, apiPut, errorText, fieldErrors } from "@/lib/api";
import { addDays, formatDueDate, todayIso } from "@/lib/format";
import { notify } from "@/lib/notify";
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
          <Button variant="outline" asChild>
            <Link href="/approvals">Approvals</Link>
          </Button>
        }
      />
      <div className="mb-4 flex flex-wrap items-center gap-x-2 gap-y-3">
        <div className="flex items-center gap-1">
          <Button variant="outline" size="icon-sm" aria-label="Previous week" title="Previous week" onClick={() => setDay(addDays(day, -7))}>
            <ChevronLeftIcon aria-hidden />
          </Button>
          <h2 className="min-w-40 text-center text-base leading-tight font-semibold sm:min-w-56 sm:text-lg" aria-live="polite">
            {sheet.data ? `${formatDueDate(sheet.data.days[0], false)} – ${formatDueDate(sheet.data.days[6])}` : "…"}
          </h2>
          <Button variant="outline" size="icon-sm" aria-label="Next week" title="Next week" onClick={() => setDay(addDays(day, 7))}>
            <ChevronRightIcon aria-hidden />
          </Button>
        </div>
        <Button variant="ghost" size="sm" disabled={day === today} onClick={() => setDay(today)}>
          This week
        </Button>
        {sheet.data ? (
          <span className="ml-auto text-sm">
            Week total: <strong className="font-semibold tabular-nums">{sheet.data.total} h</strong>
          </span>
        ) : null}
      </div>
      {error ? (
        <Alert variant="destructive" className="mb-4">
          {/* A refused number says why ("less than or equal to 24"), not only that something is wrong. */}
          {fieldErrors(save.error).hours ? `Those hours were not saved: ${fieldErrors(save.error).hours}.` : error}
        </Alert>
      ) : null}
      {sheet.isPending ? (
        <TableSkeleton rows={5} columns={5} />
      ) : sheet.error ? (
        <ErrorState error={sheet.error} onRetry={() => void sheet.refetch()} />
      ) : sheet.data.rows.length === 0 ? (
        <EmptyState
          icon={<ClockIcon />}
          title="No tasks to log time on"
          action={
            <Button variant="outline" asChild>
              <Link href="/my-work">Open My work</Link>
            </Button>
          }
        >
          Tasks assigned to you, and tasks you logged time on this week, appear here. You can also log time from a task&apos;s Time tab.
        </EmptyState>
      ) : (
        <>
          <TableCard>
            <Table>
              <TableCaption className="sr-only">Hours you logged on each task for each day of the week</TableCaption>
              <TableHeader className="bg-muted/50">
                <TableRow className="hover:bg-transparent">
                  <TableHead scope="col" className="sticky left-0 z-10 min-w-36 bg-muted px-3 sm:min-w-56">
                    Task
                  </TableHead>
                  {sheet.data.days.map((d) => (
                    <TableHead
                      key={d}
                      scope="col"
                      aria-current={d === today ? "date" : undefined}
                      className={cn("h-auto w-16 px-1 py-2 text-center text-muted-foreground sm:w-20", d === today && "text-primary")}
                    >
                      {WEEKDAY.format(new Date(`${d}T00:00:00Z`))}
                      <div className="text-xs font-normal">{formatDueDate(d, false)}</div>
                    </TableHead>
                  ))}
                  <TableHead scope="col" className="w-20 px-3 text-right">
                    Total
                  </TableHead>
                </TableRow>
              </TableHeader>
              <TableBody>
                {sheet.data.rows.map((row) => (
                  <TableRow key={row.issue.id} className="hover:bg-transparent">
                    <th scope="row" className="sticky left-0 z-10 min-w-36 bg-card px-3 py-2 text-left align-middle font-normal whitespace-normal sm:min-w-56">
                      <IssueLink issueKey={row.issue.key} className="font-mono text-xs text-muted-foreground" />{" "}
                      <IssueLink issueKey={row.issue.key} className="font-medium break-words">
                        {row.issue.title}
                      </IssueLink>
                      <div className="text-xs text-muted-foreground">{row.issue.project.name}</div>
                    </th>
                    {sheet.data.days.map((d) => {
                      const cell = row.cells[d];
                      const locked = cell?.approval === "approved" || !row.can_log || d > today;
                      return (
                        <TableCell key={d} className="px-1 py-1 text-center">
                          <Input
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
                              "mx-auto w-14 px-1 text-center tabular-nums sm:w-16 disabled:opacity-60",
                              cell?.approval === "approved" && "border-success/60 bg-success/10 dark:bg-success/15",
                              cell?.approval === "rejected" && "border-destructive bg-destructive/10 dark:bg-destructive/15",
                            )}
                            onBlur={(e) => {
                              const next = e.target.value === "" ? 0 : Number(e.target.value);
                              if (Number.isNaN(next) || next === (cell?.hours ?? 0)) return;
                              save.mutate({ issueKey: row.issue.key, date: d, hours: next }, { onSuccess: () => notify.success("Time saved.", { id: "timesheet-saved" }) });
                            }}
                          />
                        </TableCell>
                      );
                    })}
                    <TableCell className="px-3 py-2 text-right font-medium tabular-nums">{row.total || ""}</TableCell>
                  </TableRow>
                ))}
              </TableBody>
              <TableFooter className="bg-muted/30">
                <TableRow className="hover:bg-transparent">
                  <th scope="row" className="sticky left-0 z-10 bg-muted px-3 py-2 text-left font-medium">
                    Day total
                  </th>
                  {sheet.data.days.map((d) => (
                    <TableCell key={d} className={cn("px-1 py-2 text-center tabular-nums", sheet.data.day_totals[d] > 8 && "text-destructive")}>
                      {sheet.data.day_totals[d] || ""}
                    </TableCell>
                  ))}
                  <TableCell className="px-3 py-2 text-right tabular-nums">{sheet.data.total}</TableCell>
                </TableRow>
              </TableFooter>
            </Table>
          </TableCard>
          <ul className="mt-3 flex flex-wrap gap-x-5 gap-y-1.5 text-sm text-muted-foreground">
            <li className="flex items-center gap-1.5">
              <span aria-hidden className="size-3.5 rounded-sm border border-success/60 bg-success/10 dark:bg-success/15" />
              Approved: can no longer be changed
            </li>
            <li className="flex items-center gap-1.5">
              <span aria-hidden className="size-3.5 rounded-sm border border-destructive bg-destructive/10 dark:bg-destructive/15" />
              Rejected: change it to send it again
            </li>
            <li>
              A day total above 8 hours is shown in <span className="text-destructive">red</span>.
            </li>
          </ul>
        </>
      )}
    </>
  );
}
