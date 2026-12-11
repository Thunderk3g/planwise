"use client";

/** SLA report: every ticket target that crossed its SLA (docs/support-operations.md 6). */
import { useQuery } from "@tanstack/react-query";
import Link from "next/link";
import { useState } from "react";

import { IssueLink, StatusBadge } from "@/components/issue/bits";
import { EmptyState, ErrorState, Loading, StatStrip } from "@/components/page";
import { ClientFilter, DateFilter, FilterField, useDesks } from "@/components/support/shared";
import { Alert } from "@/components/ui/alert";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { NativeSelect } from "@/components/ui/native-select";
import { apiGet } from "@/lib/api";
import { formatDateTime } from "@/lib/format";
import { SLA_TARGET_LABEL, SUPPORT_LEVELS, clientName } from "@/lib/tickets";
import type { SlaReport, SlaReportItem } from "@/lib/types";

const STATE = {
  missed: { label: "Met late", tone: "warning" },
  breached: { label: "Breached", tone: "destructive" },
} as const;

export function SlaReportTab() {
  const { desks } = useDesks();
  const [filters, setFilters] = useState({ level: "", client_id: "", project_key: "", from: "", to: "" });
  const set = (changes: Partial<typeof filters>) => setFilters({ ...filters, ...changes });
  const badRange = !!filters.from && !!filters.to && filters.from > filters.to;
  const search = new URLSearchParams();
  for (const [name, value] of Object.entries(filters)) if (value) search.set(name, value);
  const query = search.toString();
  const report = useQuery({
    queryKey: ["support", "sla-report", query],
    queryFn: () => apiGet<SlaReport>(`/support/sla-report${query ? `?${query}` : ""}`),
    enabled: !badRange,
  });
  const filtered = Object.values(filters).some(Boolean);

  return (
    <div className="flex flex-col gap-4">
      <p className="text-sm text-muted-foreground">
        Every first response and resolution target that was met late, or is past due and still not met, on the service desks
        you can see. Most overdue first, within each level.
      </p>
      <div className="flex flex-wrap items-end gap-3">
        <FilterField label="Level">
          <NativeSelect className="h-9 w-32 text-foreground" value={filters.level} onChange={(e) => set({ level: e.target.value })}>
            <option value="">All levels</option>
            {SUPPORT_LEVELS.map((level) => (
              <option key={level} value={level}>
                {level}
              </option>
            ))}
          </NativeSelect>
        </FilterField>
        <ClientFilter value={filters.client_id} onChange={(client_id) => set({ client_id })} allowNone={false} />
        <FilterField label="Desk">
          <NativeSelect className="h-9 w-48 text-foreground" value={filters.project_key} onChange={(e) => set({ project_key: e.target.value })}>
            <option value="">All desks</option>
            {desks.map((desk) => (
              <option key={desk.key} value={desk.key}>
                {desk.name}
              </option>
            ))}
          </NativeSelect>
        </FilterField>
        <DateFilter label="Due from" value={filters.from} max={filters.to} onChange={(from) => set({ from })} />
        <DateFilter label="Due to" value={filters.to} min={filters.from} onChange={(to) => set({ to })} />
        {filtered ? (
          <Button variant="ghost" size="sm" onClick={() => setFilters({ level: "", client_id: "", project_key: "", from: "", to: "" })}>
            Clear filters
          </Button>
        ) : null}
      </div>
      {badRange ? (
        <Alert variant="warning">The start date is after the end date.</Alert>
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
                <Badge variant={STATE[item.state].tone}>{STATE[item.state].label}</Badge>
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
