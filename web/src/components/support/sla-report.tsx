"use client";

/** SLA report: every ticket target that crossed its SLA (docs/support-operations.md 6). */
import { keepPreviousData, useQuery } from "@tanstack/react-query";
import Link from "next/link";
import { useState } from "react";

import { IssueLink, StatusBadge } from "@/components/issue/bits";
import { useUrlFilters } from "@/components/issue/filters";
import { EmptyState, ErrorState, Loading, StatStrip } from "@/components/page";
import { ClientFilter, DateFilter, FilterField, useDesks } from "@/components/support/shared";
import { Alert } from "@/components/ui/alert";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Select } from "@/components/ui/input";
import { apiGet } from "@/lib/api";
import { formatDateTime, todayIso } from "@/lib/format";
import { SLA_TARGET_LABEL, SUPPORT_LEVELS, clientName, dueFrom, dueFromParam, urlDay } from "@/lib/tickets";
import type { SlaReport, SlaReportItem } from "@/lib/types";

const STATE = {
  missed: { label: "Met late", tone: "warn" },
  breached: { label: "Breached", tone: "danger" },
} as const;

/** Rows asked for at a time, and the most this page asks for (the API gives up to 1000). */
const PAGE = 100;
const MOST = 500;
/** Without a date the report covers targets due in the last 30 days, not all time. */
const DEFAULT_DAYS = 30;

export function SlaReportTab() {
  const { desks } = useDesks();
  // The filters are in the address: a link to a filtered report opens it filtered, and a reload
  // keeps it. No `from` there means the last 30 days; an emptied "Due from" is `from=all`.
  const url = useUrlFilters(["level", "client_id", "project_key", "from", "to"]);
  const filters = {
    level: url.values.level,
    client_id: url.values.client_id,
    project_key: url.values.project_key,
    from: dueFrom(url.values.from, todayIso(), DEFAULT_DAYS),
    to: urlDay(url.values.to),
  };
  const set = (changes: Partial<typeof filters>) =>
    url.set(changes.from === undefined ? changes : { ...changes, from: dueFromParam(changes.from) });
  const badRange = !!filters.from && !!filters.to && filters.from > filters.to;
  const search = new URLSearchParams();
  for (const [name, value] of Object.entries(filters)) if (value) search.set(name, value);
  const query = search.toString();
  // "Show more" asks for a longer list; other filters start at one page again.
  const [longer, setLonger] = useState({ query: "", limit: PAGE });
  const limit = longer.query === query ? longer.limit : PAGE;
  const report = useQuery({
    queryKey: ["support", "sla-report", query, limit],
    queryFn: () => apiGet<SlaReport>(`/support/sla-report?${query ? `${query}&` : ""}limit=${limit}`),
    enabled: !badRange,
    placeholderData: keepPreviousData,
  });
  const filtered = url.active;
  const total = report.data ? (report.data.total ?? report.data.items.length) : 0;
  const cut = report.data && total > report.data.items.length ? { shown: report.data.items.length, total } : null;

  return (
    <div className="flex flex-col gap-4">
      <p className="text-sm text-muted-foreground">
        Every first response and resolution target that was met late, or is past due and still not met, on the service desks
        you can see. Most overdue first, within each level. It starts with targets due in the last {DEFAULT_DAYS} days: change
        or empty &ldquo;Due from&rdquo; to go further back.
      </p>
      <div className="flex flex-wrap items-end gap-3">
        <FilterField label="Level">
          <Select className="h-9 w-32 text-foreground" value={filters.level} onChange={(e) => set({ level: e.target.value })}>
            <option value="">All levels</option>
            {SUPPORT_LEVELS.map((level) => (
              <option key={level} value={level}>
                {level}
              </option>
            ))}
          </Select>
        </FilterField>
        <ClientFilter value={filters.client_id} onChange={(client_id) => set({ client_id })} allowNone={false} />
        <FilterField label="Desk">
          <Select className="h-9 w-48 text-foreground" value={filters.project_key} onChange={(e) => set({ project_key: e.target.value })}>
            <option value="">All desks</option>
            {desks.map((desk) => (
              <option key={desk.key} value={desk.key}>
                {desk.name}
              </option>
            ))}
          </Select>
        </FilterField>
        <DateFilter label="Due from" value={filters.from} max={filters.to} onChange={(from) => set({ from })} />
        <DateFilter label="Due to" value={filters.to} min={filters.from} onChange={(to) => set({ to })} />
        {filtered ? (
          <Button variant="ghost" size="sm" onClick={() => url.set({ level: null, client_id: null, project_key: null, from: null, to: null })}>
            Clear filters
          </Button>
        ) : null}
      </div>
      {badRange ? (
        <Alert tone="warn">The start date is after the end date.</Alert>
      ) : report.isPending ? (
        <Loading />
      ) : report.error ? (
        <ErrorState error={report.error} />
      ) : (
        <>
          <StatStrip
            stats={SUPPORT_LEVELS.map((level) => {
              const crossed = report.data.summary?.[level] ?? 0;
              return { label: `${level} targets crossed`, value: crossed, danger: crossed > 0 };
            })}
          />
          {report.data.items.length === 0 ? (
            <EmptyState title="No targets crossed">{filtered ? "Nothing matches these filters." : "Every ticket met its SLA targets on time."}</EmptyState>
          ) : (
            <SlaTable items={report.data.items} />
          )}
          {cut ? (
            <div className="flex flex-wrap items-center gap-3">
              <p className="text-sm text-muted-foreground">
                Showing the first {cut.shown} of {cut.total} targets.
                {cut.shown >= MOST ? " Choose a shorter period or a filter to see the rest." : ""}
              </p>
              {cut.shown < MOST ? (
                <Button variant="outline" size="sm" disabled={report.isFetching} onClick={() => setLonger({ query, limit: Math.min(MOST, limit + PAGE) })}>
                  {report.isFetching ? "Loading…" : "Show more"}
                </Button>
              ) : null}
            </div>
          ) : null}
        </>
      )}
    </div>
  );
}

function SlaTable({ items }: { items: SlaReportItem[] }) {
  return (
    <div className="relative overflow-x-auto rounded-lg border">
      <table className="w-full text-left text-sm">
        <caption className="sr-only">Targets that crossed their SLA, by level, most overdue first</caption>
        <thead className="bg-muted/50 text-muted-foreground">
          <tr>
            <th scope="col" className="px-3 py-2 font-medium">Ticket</th>
            <th scope="col" className="px-3 py-2 font-medium">Desk</th>
            <th scope="col" className="px-3 py-2 font-medium">Client</th>
            <th scope="col" className="px-3 py-2 font-medium">Level</th>
            <th scope="col" className="px-3 py-2 font-medium">Target</th>
            <th scope="col" className="px-3 py-2 font-medium">State</th>
            <th scope="col" className="px-3 py-2 font-medium">Due</th>
            <th scope="col" className="px-3 py-2 font-medium">Met</th>
            <th scope="col" className="px-3 py-2 text-right font-medium">Overdue by</th>
          </tr>
        </thead>
        <tbody>
          {items.map((item) => (
            <tr key={`${item.issue.key}-${item.target}`} className="border-t align-top">
              <td className="px-3 py-2">
                <div className="flex flex-col items-start gap-1">
                  <IssueLink issueKey={item.issue.key} className="font-medium">
                    <span className="font-mono text-muted-foreground">{item.issue.key}</span> {item.issue.title}
                  </IssueLink>
                  <StatusBadge status={item.issue.status} />
                </div>
              </td>
              <td className="px-3 py-2">
                <Link href={`/p/${item.project.key}/queue`} className="hover:underline">
                  {item.project.name}
                </Link>
              </td>
              <td className="px-3 py-2">{item.client ? item.client.name : <span className="text-muted-foreground">{clientName(null)}</span>}</td>
              <td className="px-3 py-2">{item.level}</td>
              <td className="whitespace-nowrap px-3 py-2">{SLA_TARGET_LABEL[item.target]}</td>
              <td className="px-3 py-2">
                <Badge tone={STATE[item.state].tone}>{STATE[item.state].label}</Badge>
              </td>
              <td className="whitespace-nowrap px-3 py-2">{formatDateTime(item.due_at)}</td>
              <td className="whitespace-nowrap px-3 py-2">
                {item.met_at ? formatDateTime(item.met_at) : <span className="text-muted-foreground">Not yet</span>}
              </td>
              <td className="whitespace-nowrap px-3 py-2 text-right tabular-nums">{item.overdue_hours} h</td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  );
}
