"use client";

/** SLA report: every ticket target that crossed its SLA (docs/support-operations.md 6). */
import { useQuery } from "@tanstack/react-query";
import Link from "next/link";
import { useState } from "react";

import { CircleCheckIcon, XIcon } from "lucide-react";

import { DataTable } from "@/components/data-table";
import { FilterBar, FilterSelect } from "@/components/filter-bar";
import { IssueLink, StatusBadge } from "@/components/issue/bits";
import { EmptyState, ErrorState, StatStrip, TableSkeleton } from "@/components/page";
import { ClientFilter, DateFilter, FilterField, useDesks } from "@/components/support/shared";
import { LevelBadge } from "@/components/tickets/bits";
import { Alert } from "@/components/ui/alert";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { NativeSelect } from "@/components/ui/native-select";
import { Skeleton } from "@/components/ui/skeleton";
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

  const clear = () => setFilters({ level: "", client_id: "", project_key: "", from: "", to: "" });

  return (
    <div className="flex min-w-0 flex-col gap-4">
      <p className="max-w-3xl text-sm text-muted-foreground">
        Every first response and resolution target that was met late, or is past due and still not met, on the service desks
        you can see. Most overdue first, within each level.
      </p>
      <FilterBar label="Filter the SLA report" active={filtered} onClear={clear} className="mb-0 items-end">
        <FilterSelect
          label="Level"
          allLabel="All levels"
          className="min-w-32"
          value={filters.level || null}
          onValueChange={(level) => set({ level: level ?? "" })}
          options={SUPPORT_LEVELS.map((level) => ({ value: level, label: level }))}
        />
        <ClientFilter value={filters.client_id} onChange={(client_id) => set({ client_id })} allowNone={false} />
        <FilterField label="Desk">
          {(props) => (
            <NativeSelect
              {...props}
              size="sm"
              wrapperClassName="min-[420px]:w-48"
              className={filters.project_key ? "border-primary" : undefined}
              value={filters.project_key}
              onChange={(e) => set({ project_key: e.target.value })}
            >
              <option value="">All desks</option>
              {desks.map((desk) => (
                <option key={desk.key} value={desk.key}>
                  {desk.name}
                </option>
              ))}
            </NativeSelect>
          )}
        </FilterField>
        <DateFilter label="Due from" value={filters.from} max={filters.to} onChange={(from) => set({ from })} />
        <DateFilter label="Due to" value={filters.to} min={filters.from} onChange={(to) => set({ to })} />
      </FilterBar>
      {badRange ? (
        <Alert variant="warning">The start date is after the end date. Change one of them to see the report.</Alert>
      ) : report.isPending ? (
        <div className="flex flex-col gap-4">
          <Skeleton className="h-[4.75rem] w-full rounded-lg" />
          <TableSkeleton rows={5} columns={5} />
        </div>
      ) : report.error ? (
        <ErrorState error={report.error} onRetry={() => void report.refetch()} />
      ) : (
        <>
          <StatStrip
            stats={SUPPORT_LEVELS.map((level) => {
              const crossed = report.data.summary?.[level] ?? 0;
              return { label: `${level} targets crossed`, value: crossed, danger: crossed > 0 };
            })}
          />
          {report.data.items.length === 0 ? (
            filtered ? (
              <EmptyState
                compact
                title="Nothing matches these filters"
                action={
                  <Button variant="outline" size="sm" onClick={clear}>
                    <XIcon aria-hidden />
                    Clear filters
                  </Button>
                }
              >
                No target was crossed for this level, client, desk and dates.
              </EmptyState>
            ) : (
              <EmptyState icon={<CircleCheckIcon />} title="No targets crossed">
                Every ticket met its SLA targets on time.
              </EmptyState>
            )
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
    <DataTable
      caption="Targets that crossed their SLA, by level, most overdue first"
      rows={items}
      rowKey={(item) => `${item.issue.key}-${item.target}`}
      columns={[
        {
          key: "ticket",
          header: "Ticket",
          rowHeader: true,
          cell: (item) => (
            <div className="flex min-w-40 flex-col items-start gap-1">
              <IssueLink issueKey={item.issue.key} className="font-medium break-words">
                <span className="font-mono text-xs font-normal text-muted-foreground">{item.issue.key}</span> {item.issue.title}
              </IssueLink>
              <StatusBadge status={item.issue.status} />
              <span className="text-xs text-muted-foreground lg:hidden">
                {item.project.name} · {clientName(item.client)}
              </span>
              <span className="text-xs text-muted-foreground sm:hidden">
                {SLA_TARGET_LABEL[item.target]} target, {item.overdue_hours} h overdue
              </span>
            </div>
          ),
        },
        {
          key: "desk",
          header: "Desk",
          hideBelow: "lg",
          className: "whitespace-normal",
          sortValue: (item) => item.project.name,
          cell: (item) => (
            <Link href={`/p/${item.project.key}/queue`} className="hover:underline">
              {item.project.name}
            </Link>
          ),
        },
        {
          key: "client",
          header: "Client",
          hideBelow: "lg",
          className: "whitespace-normal",
          sortValue: (item) => item.client?.name ?? null,
          cell: (item) => (item.client ? item.client.name : <span className="text-muted-foreground">{clientName(null)}</span>),
        },
        { key: "level", header: "Level", hideBelow: "sm", sortValue: (item) => item.level, cell: (item) => <LevelBadge level={item.level} /> },
        { key: "target", header: "Target", hideBelow: "sm", cell: (item) => SLA_TARGET_LABEL[item.target] },
        { key: "state", header: "State", cell: (item) => <Badge variant={STATE[item.state].tone}>{STATE[item.state].label}</Badge> },
        {
          key: "due",
          header: "Due and met",
          hideBelow: "md",
          sortValue: (item) => item.due_at,
          cell: (item) => (
            <div className="flex flex-col">
              <span>{formatDateTime(item.due_at)}</span>
              <span className="text-xs text-muted-foreground">{item.met_at ? `Met ${formatDateTime(item.met_at)}` : "Not met yet"}</span>
            </div>
          ),
        },
        { key: "overdue", header: "Overdue by", hideBelow: "sm", align: "right", sortValue: (item) => item.overdue_hours, cell: (item) => `${item.overdue_hours} h` },
      ]}
    />
  );
}
