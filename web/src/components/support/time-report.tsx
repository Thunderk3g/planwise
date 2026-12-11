"use client";

/** Time report: hours per person and day, support against implementation (docs/support-operations.md 7). */
import { useQuery } from "@tanstack/react-query";
import { ChevronDownIcon, ChevronLeftIcon, ChevronRightIcon, ClockIcon, FilterIcon } from "lucide-react";
import { Fragment, useState } from "react";

import { TableCard } from "@/components/data-table";
import { FilterBar } from "@/components/filter-bar";
import { useUrlFilters } from "@/components/issue/filters";
import { EmptyState, ErrorState, Section, StatStrip, TableSkeleton } from "@/components/page";
import { hours } from "@/components/project/planning";
import { ClientFilter, DateFilter, FilterField, NumberCell } from "@/components/support/shared";
import { useMe } from "@/components/session";
import { Alert } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { NativeSelect } from "@/components/ui/native-select";
import { Skeleton } from "@/components/ui/skeleton";
import { Table, TableBody, TableCaption, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table";
import { Tooltip, TooltipContent, TooltipTrigger } from "@/components/ui/tooltip";
import { UserAvatar } from "@/components/user-avatar";
import { apiGet } from "@/lib/api";
import { addDays, formatDueDate, todayIso } from "@/lib/format";
import { NO_CLIENT, clientName, daysBetween, timeRange, weekOf } from "@/lib/tickets";
import type { AdminUser, TimeReport } from "@/lib/types";

const MAX_DAYS = 92;
const WEEKDAY = new Intl.DateTimeFormat("en-GB", { weekday: "short", timeZone: "UTC" });

function dayLabel(day: string) {
  return `${WEEKDAY.format(new Date(`${day}T00:00:00Z`))} ${formatDueDate(day)}`;
}

export function TimeReportTab() {
  const me = useMe();
  const isAdmin = me.user.is_admin;
  const thisWeek = weekOf(todayIso());
  // The filters are in the address: a link to a week, a person or a client opens just that,
  // and a reload keeps it. No dates there means this week.
  const url = useUrlFilters(["from", "to", "user_id", "client_id"]);
  const range = timeRange(url.values.from, url.values.to, todayIso());
  // A date field that was emptied: nothing to put in the address until a new date is chosen.
  const [emptied, setEmptied] = useState({ from: false, to: false });
  const from = emptied.from ? "" : range.from;
  const to = emptied.to ? "" : range.to;
  const setDates = (next: { from: string; to: string }) => {
    setEmptied({ from: !next.from, to: !next.to });
    url.set({ ...(next.from ? { from: next.from } : {}), ...(next.to ? { to: next.to } : {}) });
  };
  const setFrom = (day: string) => setDates({ from: day, to });
  const setTo = (day: string) => setDates({ from, to: day });
  const userId = url.values.user_id;
  const setUserId = (id: string) => url.set({ user_id: id });
  const clientId = url.values.client_id;
  const setClientId = (id: string) => url.set({ client_id: id });
  const people = useQuery({
    queryKey: ["admin", "users"],
    queryFn: () => apiGet<{ users: AdminUser[] }>("/admin/users"),
    enabled: isAdmin,
  });

  const problem = !from || !to
    ? "Choose both dates."
    : from > to
      ? "The start date is after the end date."
      : daysBetween(from, to) > MAX_DAYS
        ? `Choose at most ${MAX_DAYS} days.`
        : null;
  const search = new URLSearchParams({ from, to });
  if (isAdmin && userId) search.set("user_id", userId);
  if (clientId) search.set("client_id", clientId);
  // The detail rows behind the totals are not shown here: don't download them.
  search.set("include_rows", "false");
  const query = search.toString();
  const report = useQuery({
    queryKey: ["support", "time", query],
    queryFn: () => apiGet<TimeReport>(`/support/time-report?${query}`),
    enabled: !problem,
  });
  const shiftWeek = (weeks: number) => {
    setDates(weekOf(addDays(from || thisWeek.from, weeks * 7)));
  };
  const staff = (people.data?.users ?? []).filter((u) => u.account_type !== "requester");

  const thisWeekShown = from === thisWeek.from && to === thisWeek.to;
  const narrowed = !!(userId || clientId) || !thisWeekShown;
  // One change to the address: this week (no dates there), everyone, every client.
  const clear = () => {
    setEmptied({ from: false, to: false });
    url.set({ from: null, to: null, user_id: null, client_id: null });
  };

  return (
    <div className="flex min-w-0 flex-col gap-4">
      <p className="max-w-3xl text-sm text-muted-foreground">
        Hours logged on tickets count as support; hours on other items count as implementation work.{" "}
        {isAdmin ? "As an admin you see everyone's time." : "You see your own time."}
      </p>
      <FilterBar label="Filter the time report" active={narrowed} onClear={clear} className="mb-0 items-end">
        <DateFilter label="From" value={from} max={to} required onChange={setFrom} />
        <DateFilter label="To" value={to} min={from} required onChange={setTo} />
        <div role="group" aria-label="Week" className="flex items-center gap-1">
          <Tooltip>
            <TooltipTrigger asChild>
              <Button variant="outline" size="icon-sm" aria-label="Previous week" onClick={() => shiftWeek(-1)}>
                <ChevronLeftIcon aria-hidden />
              </Button>
            </TooltipTrigger>
            <TooltipContent>Previous week</TooltipContent>
          </Tooltip>
          <Button
            variant={thisWeekShown ? "secondary" : "outline"}
            size="sm"
            aria-pressed={thisWeekShown}
            onClick={() => {
              setEmptied({ from: false, to: false });
              url.set({ from: null, to: null });
            }}
          >
            This week
          </Button>
          <Tooltip>
            <TooltipTrigger asChild>
              <Button variant="outline" size="icon-sm" aria-label="Next week" onClick={() => shiftWeek(1)}>
                <ChevronRightIcon aria-hidden />
              </Button>
            </TooltipTrigger>
            <TooltipContent>Next week</TooltipContent>
          </Tooltip>
        </div>
        {isAdmin ? (
          <FilterField label="Person">
            {(props) => (
              <NativeSelect
                {...props}
                size="sm"
                wrapperClassName="min-[420px]:w-48"
                className={userId ? "border-primary" : undefined}
                value={userId}
                onChange={(e) => setUserId(e.target.value)}
              >
                <option value="">Everyone</option>
                {staff.map((user) => (
                  <option key={user.id} value={user.id}>
                    {user.display_name}
                    {user.is_active ? "" : " (deactivated)"}
                  </option>
                ))}
              </NativeSelect>
            )}
          </FilterField>
        ) : null}
        <ClientFilter value={clientId} onChange={setClientId} known={report.data?.by_client.map((row) => row.client)} />
      </FilterBar>
      {problem ? (
        <Alert variant="warning">{problem}</Alert>
      ) : report.isPending ? (
        <div className="flex flex-col gap-4">
          <Skeleton className="h-[4.75rem] w-full rounded-lg" />
          <TableSkeleton rows={5} columns={5} />
        </div>
      ) : report.error ? (
        <ErrorState error={report.error} onRetry={() => void report.refetch()} />
      ) : (
        <ReportBody report={report.data} showPerson={isAdmin} onClient={setClientId} clientFiltered={!!clientId} />
      )}
    </div>
  );
}

function ReportBody({
  report,
  showPerson,
  onClient,
  clientFiltered,
}: {
  report: TimeReport;
  showPerson: boolean;
  onClient: (clientId: string) => void;
  clientFiltered: boolean;
}) {
  return (
    <>
      <StatStrip
        stats={[
          { label: "Support", value: hours(report.totals.support_hours), detail: "Time on tickets" },
          { label: "Implementation", value: hours(report.totals.implementation_hours), detail: "Time on other items" },
          { label: "Total", value: hours(report.totals.total_hours) },
        ]}
      />
      {report.by_user_day.length === 0 ? (
        <EmptyState icon={<ClockIcon />} title="No time logged">
          Nobody logged time in these dates{clientFiltered ? " for this client" : ""}. Choose another week, or log time on an item or a ticket.
        </EmptyState>
      ) : (
        <>
          <ByUserDay rows={report.by_user_day} showPerson={showPerson} />
          <ByClient rows={report.by_client} onClient={onClient} clientFiltered={clientFiltered} />
        </>
      )}
    </>
  );
}

function ByUserDay({ rows, showPerson }: { rows: TimeReport["by_user_day"]; showPerson: boolean }) {
  const [open, setOpen] = useState<Set<string>>(new Set());
  const toggle = (key: string) => {
    const next = new Set(open);
    if (next.has(key)) next.delete(key);
    else next.add(key);
    setOpen(next);
  };
  const columns = showPerson ? 6 : 5;
  return (
    <Section title={`By ${showPerson ? "person and " : ""}day`} description="Open a day to see its hours by client." className="min-w-0">
      <TableCard>
        <Table>
          <TableCaption className="sr-only">Hours by {showPerson ? "person and " : ""}day, support and implementation</TableCaption>
          <TableHeader className="bg-muted/50">
            <TableRow className="hover:bg-transparent">
              <TableHead className="px-3">Day</TableHead>
              {showPerson ? <TableHead className="hidden px-3 sm:table-cell">Person</TableHead> : null}
              <TableHead className="px-3 text-right">Support</TableHead>
              <TableHead className="hidden px-3 text-right sm:table-cell">Implementation</TableHead>
              <TableHead className="px-3 text-right">Total</TableHead>
              <TableHead className="w-10 px-3">
                <span className="sr-only">By client</span>
              </TableHead>
            </TableRow>
          </TableHeader>
          <TableBody>
            {rows.map((row) => {
              const key = `${row.date}:${row.user.id}`;
              const expanded = open.has(key);
              const regionId = `time-clients-${row.date}-${row.user.id}`;
              return (
                <Fragment key={key}>
                  <TableRow>
                    <th scope="row" className="px-3 py-2.5 text-left align-middle font-normal">
                      <span className="whitespace-nowrap">{dayLabel(row.date)}</span>
                      {showPerson ? <span className="block text-xs text-muted-foreground sm:hidden">{row.user.display_name}</span> : null}
                    </th>
                    {showPerson ? (
                      <TableCell className="hidden px-3 py-2.5 sm:table-cell">
                        <span className="inline-flex items-center gap-1.5">
                          <UserAvatar name={row.user.display_name} />
                          {row.user.display_name}
                        </span>
                      </TableCell>
                    ) : null}
                    <NumberCell value={hours(row.support_hours)} />
                    <NumberCell value={hours(row.implementation_hours)} className="hidden sm:table-cell" />
                    <NumberCell value={hours(row.total_hours)} className="font-medium" />
                    <TableCell className="px-3 py-1 text-right">
                      <Button
                        size="sm"
                        variant="ghost"
                        aria-expanded={expanded}
                        aria-controls={regionId}
                        aria-label={`${expanded ? "Hide" : "Show"} clients for ${showPerson ? `${row.user.display_name}, ` : ""}${dayLabel(row.date)}`}
                        onClick={() => toggle(key)}
                      >
                        <span className="max-sm:sr-only">{expanded ? "Hide clients" : "By client"}</span>
                        <ChevronDownIcon aria-hidden className={expanded ? "rotate-180" : undefined} />
                      </Button>
                    </TableCell>
                  </TableRow>
                  {expanded ? (
                    <TableRow id={regionId} className="bg-muted/30 hover:bg-muted/30">
                      <TableCell colSpan={columns} className="px-3 py-2.5 whitespace-normal">
                        <ul className="flex flex-col gap-1.5">
                          {row.clients.map((c) => (
                            <li key={c.client?.id ?? NO_CLIENT} className="flex flex-wrap gap-x-4 gap-y-0.5">
                              <span className="w-full font-medium sm:w-auto sm:min-w-40">{clientName(c.client)}</span>
                              <span className="tabular-nums">Support {hours(c.support_hours)}</span>
                              <span className="tabular-nums">Implementation {hours(c.implementation_hours)}</span>
                            </li>
                          ))}
                        </ul>
                      </TableCell>
                    </TableRow>
                  ) : null}
                </Fragment>
              );
            })}
          </TableBody>
        </Table>
      </TableCard>
    </Section>
  );
}

function ByClient({
  rows,
  onClient,
  clientFiltered,
}: {
  rows: TimeReport["by_client"];
  onClient: (clientId: string) => void;
  clientFiltered: boolean;
}) {
  return (
    <Section title="By client" description={clientFiltered ? undefined : "Choose “Show only” to see one client's days above."} className="min-w-0">
      <TableCard>
        <Table>
          <TableCaption className="sr-only">Hours by client, support and implementation</TableCaption>
          <TableHeader className="bg-muted/50">
            <TableRow className="hover:bg-transparent">
              <TableHead className="px-3">Client</TableHead>
              <TableHead className="px-3 text-right">Support</TableHead>
              <TableHead className="hidden px-3 text-right sm:table-cell">Implementation</TableHead>
              <TableHead className="px-3 text-right">Total</TableHead>
              {clientFiltered ? null : (
                <TableHead className="w-10 px-3">
                  <span className="sr-only">Filter</span>
                </TableHead>
              )}
            </TableRow>
          </TableHeader>
          <TableBody>
            {rows.map((row) => (
              <TableRow key={row.client?.id ?? NO_CLIENT}>
                <th scope="row" className="px-3 py-2.5 text-left align-middle font-medium whitespace-normal">
                  {clientName(row.client)}
                </th>
                <NumberCell value={hours(row.support_hours)} />
                <NumberCell value={hours(row.implementation_hours)} className="hidden sm:table-cell" />
                <NumberCell value={hours(row.total_hours)} className="font-medium" />
                {clientFiltered ? null : (
                  <TableCell className="px-3 py-1 text-right">
                    <Button
                      size="sm"
                      variant="ghost"
                      aria-label={`Show only ${clientName(row.client)}`}
                      onClick={() => onClient(row.client?.id ?? NO_CLIENT)}
                    >
                      <FilterIcon aria-hidden />
                      <span className="max-sm:sr-only">Show only</span>
                    </Button>
                  </TableCell>
                )}
              </TableRow>
            ))}
          </TableBody>
        </Table>
      </TableCard>
    </Section>
  );
}
