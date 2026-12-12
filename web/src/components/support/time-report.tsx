"use client";

/** Time report: hours per person and day, support against implementation (docs/support-operations.md 7). */
import { useQuery } from "@tanstack/react-query";
import { Fragment, useState } from "react";

import { useUrlFilters } from "@/components/issue/filters";
import { EmptyState, ErrorState, Loading, StatStrip } from "@/components/page";
import { hours } from "@/components/project/planning";
import { ClientFilter, DateFilter, FilterField, NumberCell } from "@/components/support/shared";
import { useMe } from "@/components/session";
import { Alert } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import { Select } from "@/components/ui/input";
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

  return (
    <div className="flex flex-col gap-4">
      <p className="text-sm text-muted-foreground">
        Hours logged on tickets count as support; hours on other items count as implementation work.{" "}
        {isAdmin ? "As an admin you see everyone's time." : "You see your own time."}
      </p>
      <div className="flex flex-wrap items-end gap-3">
        <DateFilter label="From" value={from} max={to} required onChange={setFrom} />
        <DateFilter label="To" value={to} min={from} required onChange={setTo} />
        <div className="flex gap-1">
          <Button variant="outline" size="sm" aria-label="Previous week" onClick={() => shiftWeek(-1)}>
            ←
          </Button>
          <Button
            variant="ghost"
            size="sm"
            onClick={() => {
              setEmptied({ from: false, to: false });
              url.set({ from: null, to: null });
            }}
          >
            This week
          </Button>
          <Button variant="outline" size="sm" aria-label="Next week" onClick={() => shiftWeek(1)}>
            →
          </Button>
        </div>
        {isAdmin ? (
          <FilterField label="Person">
            <Select className="h-9 w-48 text-foreground" value={userId} onChange={(e) => setUserId(e.target.value)}>
              <option value="">Everyone</option>
              {staff.map((user) => (
                <option key={user.id} value={user.id}>
                  {user.display_name}
                  {user.is_active ? "" : " (deactivated)"}
                </option>
              ))}
            </Select>
          </FilterField>
        ) : null}
        <ClientFilter value={clientId} onChange={setClientId} known={report.data?.by_client.map((row) => row.client)} />
      </div>
      {problem ? (
        <Alert tone="warn">{problem}</Alert>
      ) : report.isPending ? (
        <Loading />
      ) : report.error ? (
        <ErrorState error={report.error} />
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
        <EmptyState title="No time logged">Nobody logged time in these dates{clientFiltered ? " for this client" : ""}.</EmptyState>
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
    <Card>
      <CardHeader>
        <CardTitle>By {showPerson ? "person and " : ""}day</CardTitle>
        <p className="text-sm text-muted-foreground">Open a day to see its hours by client.</p>
      </CardHeader>
      <CardContent className="relative overflow-x-auto">
        <table className="w-full text-left text-sm">
          <caption className="sr-only">Hours by {showPerson ? "person and " : ""}day, support and implementation</caption>
          <thead className="text-muted-foreground">
            <tr className="border-b">
              <th scope="col" className="py-2 pr-3 font-medium">Day</th>
              {showPerson ? <th scope="col" className="px-3 py-2 font-medium">Person</th> : null}
              <th scope="col" className="px-3 py-2 text-right font-medium">Support</th>
              <th scope="col" className="px-3 py-2 text-right font-medium">Implementation</th>
              <th scope="col" className="px-3 py-2 text-right font-medium">Total</th>
              <th scope="col" className="py-2 pl-3 font-medium">
                <span className="sr-only">By client</span>
              </th>
            </tr>
          </thead>
          <tbody>
            {rows.map((row) => {
              const key = `${row.date}:${row.user.id}`;
              const expanded = open.has(key);
              const regionId = `time-clients-${row.date}-${row.user.id}`;
              return (
                <Fragment key={key}>
                  <tr className="border-b align-top">
                    <td className="whitespace-nowrap py-2 pr-3">{dayLabel(row.date)}</td>
                    {showPerson ? <td className="px-3 py-2">{row.user.display_name}</td> : null}
                    <NumberCell value={hours(row.support_hours)} />
                    <NumberCell value={hours(row.implementation_hours)} />
                    <NumberCell value={hours(row.total_hours)} className="font-medium" />
                    <td className="py-1 pl-3 text-right">
                      <Button
                        size="sm"
                        variant="ghost"
                        aria-expanded={expanded}
                        aria-controls={regionId}
                        aria-label={`${expanded ? "Hide" : "Show"} clients for ${showPerson ? `${row.user.display_name}, ` : ""}${dayLabel(row.date)}`}
                        onClick={() => toggle(key)}
                      >
                        {expanded ? "Hide clients" : "By client"}
                      </Button>
                    </td>
                  </tr>
                  {expanded ? (
                    <tr id={regionId} className="border-b bg-muted/30">
                      <td colSpan={columns} className="px-3 py-2">
                        <ul className="flex flex-col gap-1">
                          {row.clients.map((c) => (
                            <li key={c.client?.id ?? NO_CLIENT} className="flex flex-wrap gap-x-4 gap-y-0.5">
                              <span className="min-w-40 font-medium">{clientName(c.client)}</span>
                              <span className="tabular-nums">Support {hours(c.support_hours)}</span>
                              <span className="tabular-nums">Implementation {hours(c.implementation_hours)}</span>
                            </li>
                          ))}
                        </ul>
                      </td>
                    </tr>
                  ) : null}
                </Fragment>
              );
            })}
          </tbody>
        </table>
      </CardContent>
    </Card>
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
    <Card>
      <CardHeader>
        <CardTitle>By client</CardTitle>
      </CardHeader>
      <CardContent className="relative overflow-x-auto">
        <table className="w-full text-left text-sm">
          <caption className="sr-only">Hours by client, support and implementation</caption>
          <thead className="text-muted-foreground">
            <tr className="border-b">
              <th scope="col" className="py-2 pr-3 font-medium">Client</th>
              <th scope="col" className="px-3 py-2 text-right font-medium">Support</th>
              <th scope="col" className="px-3 py-2 text-right font-medium">Implementation</th>
              <th scope="col" className="px-3 py-2 text-right font-medium">Total</th>
              {clientFiltered ? null : (
                <th scope="col" className="py-2 pl-3 font-medium">
                  <span className="sr-only">Filter</span>
                </th>
              )}
            </tr>
          </thead>
          <tbody>
            {rows.map((row) => (
              <tr key={row.client?.id ?? NO_CLIENT} className="border-b last:border-0">
                <td className="py-2 pr-3 font-medium">{clientName(row.client)}</td>
                <NumberCell value={hours(row.support_hours)} />
                <NumberCell value={hours(row.implementation_hours)} />
                <NumberCell value={hours(row.total_hours)} className="font-medium" />
                {clientFiltered ? null : (
                  <td className="py-1 pl-3 text-right">
                    <Button
                      size="sm"
                      variant="ghost"
                      aria-label={`Show only ${clientName(row.client)}`}
                      onClick={() => onClient(row.client?.id ?? NO_CLIENT)}
                    >
                      Show only
                    </Button>
                  </td>
                )}
              </tr>
            ))}
          </tbody>
        </table>
      </CardContent>
    </Card>
  );
}
