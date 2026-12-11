"use client";

/** Support overview: tickets by client, status and desk (docs/support-operations.md 5). */
import { useQueries } from "@tanstack/react-query";
import { ChevronDownIcon, ChevronRightIcon, TicketIcon } from "lucide-react";
import Link from "next/link";
import { Fragment, useState } from "react";

import { DataTable, TableCard } from "@/components/data-table";
import { FilterBar } from "@/components/filter-bar";
import { IssueLink, StatusBadge } from "@/components/issue/bits";
import { EmptyState, ErrorState, ListSkeleton, Section, StatStrip, TableSkeleton } from "@/components/page";
import { DateFilter, NumberCell, useDesks, useOverview, type Desk } from "@/components/support/shared";
import { LevelBadge, SlaBadge } from "@/components/tickets/bits";
import { Alert } from "@/components/ui/alert";
import { Skeleton } from "@/components/ui/skeleton";
import { Table, TableBody, TableCaption, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table";
import { UserAvatar } from "@/components/user-avatar";
import { apiGet } from "@/lib/api";
import { NO_CLIENT, SUPPORT_LEVELS, clientName } from "@/lib/tickets";
import type { ClientRef, QueuePage, SupportOverview, TicketCounts } from "@/lib/types";

export function OverviewTab() {
  const [from, setFrom] = useState("");
  const [to, setTo] = useState("");
  const badRange = !!from && !!to && from > to;
  const overview = useOverview(from, to, !badRange);

  const clearDates = () => {
    setFrom("");
    setTo("");
  };

  return (
    <div className="flex min-w-0 flex-col gap-4">
      <FilterBar label="Filter by the date a ticket was raised" active={!!(from || to)} onClear={clearDates} className="mb-0 items-end">
        <DateFilter label="Raised from" value={from} max={to} onChange={setFrom} />
        <DateFilter label="Raised to" value={to} min={from} onChange={setTo} />
      </FilterBar>
      <p className="text-sm text-muted-foreground">
        {from || to ? "Tickets raised in these dates" : "Every ticket"} on the service desks you can see.
      </p>
      {badRange ? (
        <Alert variant="warning">The start date is after the end date. Change one of them to see the tickets.</Alert>
      ) : overview.isPending ? (
        <div className="flex flex-col gap-4">
          <Skeleton className="h-[4.75rem] w-full rounded-lg" />
          <TableSkeleton rows={4} columns={4} />
        </div>
      ) : overview.error ? (
        <ErrorState error={overview.error} onRetry={() => void overview.refetch()} />
      ) : (
        <OverviewBody data={overview.data} filtered={!!(from || to)} />
      )}
    </div>
  );
}

function OverviewBody({ data, filtered }: { data: SupportOverview; filtered: boolean }) {
  const total = data.totals.open + data.totals.closed;
  return (
    <>
      <StatStrip
        stats={[
          { label: "Open", value: data.totals.open },
          { label: "Closed", value: data.totals.closed },
          { label: "Missed an SLA target", value: data.totals.breached, danger: data.totals.breached > 0 },
        ]}
      />
      {total === 0 ? (
        <EmptyState icon={<TicketIcon />} title="No tickets">
          {filtered
            ? "No tickets were raised on the service desks you can see in these dates. Try other dates, or clear the filters."
            : "No tickets yet on the service desks you can see. They show here once people raise requests in the help portal."}
        </EmptyState>
      ) : (
        <>
          <ByClient rows={data.by_client} />
          <div className="grid items-start gap-x-4 gap-y-6 lg:grid-cols-2">
            <ByStatus rows={data.by_status} />
            <ByDesk rows={data.by_desk} />
          </div>
        </>
      )}
    </>
  );
}

function clientParam(client: ClientRef | null) {
  return client?.id ?? NO_CLIENT;
}

function LevelCounts({ counts }: { counts: TicketCounts | undefined }) {
  if (!counts || counts.open + counts.closed === 0) return <span className="text-muted-foreground">–</span>;
  return (
    <span className="flex flex-col text-xs leading-5">
      <span>{counts.open} open</span>
      <span className="text-muted-foreground">{counts.closed} closed</span>
      {counts.breached ? <span className="font-semibold text-destructive">{counts.breached} breached</span> : null}
    </span>
  );
}

function ByClient({ rows }: { rows: SupportOverview["by_client"] }) {
  const [open, setOpen] = useState<string | null>(null);
  return (
    <Section
      title="By client"
      description="Breached counts tickets that missed a target or are past due. Choose a client to see its open tickets."
      className="min-w-0"
    >
      <TableCard>
        <Table>
          <TableCaption className="sr-only">Tickets by client, most open first</TableCaption>
          <TableHeader className="bg-muted/50">
            <TableRow className="hover:bg-transparent">
              <TableHead className="px-3">Client</TableHead>
              <TableHead className="px-3 text-right">Open</TableHead>
              <TableHead className="px-3 text-right">Closed</TableHead>
              <TableHead className="px-3 text-right">Breached</TableHead>
              {SUPPORT_LEVELS.map((level) => (
                <TableHead key={level} className="hidden px-3 md:table-cell">
                  {level}
                </TableHead>
              ))}
            </TableRow>
          </TableHeader>
          <TableBody>
            {rows.map((row) => {
              const id = clientParam(row.client);
              const expanded = open === id;
              const Chevron = expanded ? ChevronDownIcon : ChevronRightIcon;
              return (
                <Fragment key={id}>
                  <TableRow className="align-top">
                    <th scope="row" className="px-3 py-2.5 text-left font-normal whitespace-normal">
                      <button
                        type="button"
                        aria-expanded={expanded}
                        aria-controls={`client-tickets-${id}`}
                        className="-mx-1.5 inline-flex items-start gap-1 rounded-sm px-1.5 py-0.5 text-left font-medium outline-none hover:underline focus-visible:ring-[3px] focus-visible:ring-ring/50"
                        onClick={() => setOpen(expanded ? null : id)}
                      >
                        <Chevron aria-hidden className="mt-0.5 size-4 shrink-0 text-muted-foreground" />
                        {clientName(row.client)}
                      </button>
                    </th>
                    <NumberCell value={row.open} />
                    <NumberCell value={row.closed} />
                    <NumberCell value={row.breached} danger={row.breached > 0} />
                    {SUPPORT_LEVELS.map((level) => (
                      <TableCell key={level} className="hidden px-3 py-2.5 md:table-cell">
                        <LevelCounts counts={row.by_level?.[level]} />
                      </TableCell>
                    ))}
                  </TableRow>
                  {expanded ? (
                    <TableRow id={`client-tickets-${id}`} className="bg-muted/30 hover:bg-muted/30">
                      <TableCell colSpan={4 + SUPPORT_LEVELS.length} className="px-3 py-3 whitespace-normal">
                        <ClientTickets client={row.client} levels={row.by_level} />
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

/** The client's open tickets on each desk, from the desks' queues. */
function ClientTickets({ client, levels }: { client: ClientRef | null; levels: SupportOverview["by_client"][number]["by_level"] }) {
  const { desks, isPending: desksPending } = useDesks();
  const clientId = clientParam(client);
  const queues = useQueries({
    queries: desks.map((desk) => ({
      // Not the queue page's key: that one holds infinite-query pages.
      queryKey: ["support", "client-queue", desk.key, clientId],
      queryFn: () =>
        apiGet<QueuePage>(`/projects/${encodeURIComponent(desk.key)}/queue?${new URLSearchParams({ view: "open", client_id: clientId }).toString()}`),
    })),
  });
  const loading = desksPending || queues.some((q) => q.isPending);
  const withTickets = desks
    .map((desk, i) => ({ desk, query: queues[i] }))
    .filter(({ query }) => query.error || (query.data && query.data.items.length > 0));

  return (
    <div className="flex min-w-0 flex-col gap-3">
      {/* On a phone the per-level columns are hidden, so the counts are repeated here. */}
      <dl className="grid grid-cols-3 gap-2 md:hidden">
        {SUPPORT_LEVELS.map((level) => (
          <div key={level} className="rounded-md border bg-card px-2 py-1.5">
            <dt className="text-xs font-medium text-muted-foreground">{level}</dt>
            <dd>
              <LevelCounts counts={levels?.[level]} />
            </dd>
          </div>
        ))}
      </dl>
      <h3 className="font-semibold">Open tickets for {clientName(client)}</h3>
      {withTickets.map(({ desk, query }) => (
        <DeskTickets key={desk.key} desk={desk} clientId={clientId} page={query.data} error={query.error} onRetry={() => void query.refetch()} />
      ))}
      {loading ? (
        <ListSkeleton rows={2} />
      ) : withTickets.length === 0 ? (
        <p className="text-sm text-muted-foreground">No open tickets right now.</p>
      ) : null}
      <p className="text-xs text-muted-foreground">
        These are open now, whatever the dates above.
        {desks.length ? (
          <>
            {" "}Resolved tickets are in each desk&apos;s queue:{" "}
            {desks.map((desk, i) => (
              <Fragment key={desk.key}>
                {i ? ", " : null}
                <Link className="underline" href={`/p/${desk.key}/queue?view=resolved&client_id=${encodeURIComponent(clientId)}`}>
                  {desk.name}
                </Link>
              </Fragment>
            ))}
            .
          </>
        ) : null}
      </p>
    </div>
  );
}

function DeskTickets({ desk, clientId, page, error, onRetry }: { desk: Desk; clientId: string; page?: QueuePage; error: unknown; onRetry: () => void }) {
  const more = !!page?.next_cursor;
  return (
    <section aria-label={`${desk.name} tickets`} className="flex min-w-0 flex-col gap-1.5">
      <div className="flex flex-wrap items-baseline justify-between gap-2">
        <h4 className="text-sm font-medium">{desk.name}</h4>
        <Link className="text-sm font-medium text-primary hover:underline" href={`/p/${desk.key}/queue?client_id=${encodeURIComponent(clientId)}`}>
          {more ? "See all in the queue" : "Open in the queue"}
        </Link>
      </div>
      {error ? (
        <ErrorState error={error} onRetry={onRetry} />
      ) : (
        <ul className="flex flex-col divide-y rounded-md border bg-card">
          {page?.items.map(({ issue, ticket }) => (
            <li key={issue.id} className="flex flex-col gap-1.5 px-3 py-2 text-sm sm:flex-row sm:items-center sm:gap-3">
              <span className="flex min-w-0 flex-1 items-baseline gap-2">
                <span className="shrink-0 font-mono text-xs text-muted-foreground">{issue.key}</span>
                <IssueLink issueKey={issue.key} className="min-w-0 font-medium break-words">
                  {issue.title}
                </IssueLink>
              </span>
              <span className="flex flex-wrap items-center gap-1.5">
                <LevelBadge level={ticket.level} />
                <StatusBadge status={issue.status} />
                <SlaBadge name="first_response" target={ticket.first_response} compact />
                <SlaBadge name="resolution" target={ticket.resolution} compact />
                {issue.assignee ? (
                  <span className="inline-flex items-center gap-1.5">
                    <UserAvatar name={issue.assignee.display_name} />
                    {issue.assignee.display_name}
                  </span>
                ) : (
                  <span className="text-muted-foreground">Unassigned</span>
                )}
              </span>
            </li>
          ))}
        </ul>
      )}
    </section>
  );
}

function ByStatus({ rows }: { rows: SupportOverview["by_status"] }) {
  return (
    <Section title="By status" className="min-w-0">
      <DataTable
        caption="Tickets by status"
        rows={rows}
        rowKey={(row) => `${row.category}-${row.name}`}
        columns={[
          { key: "status", header: "Status", rowHeader: true, cell: (row) => <StatusBadge status={row} /> },
          { key: "count", header: "Tickets", align: "right", sortValue: (row) => row.count, cell: (row) => row.count },
        ]}
      />
    </Section>
  );
}

function ByDesk({ rows }: { rows: SupportOverview["by_desk"] }) {
  return (
    <Section title="By desk" className="min-w-0">
      <DataTable
        caption="Tickets by service desk"
        rows={rows}
        rowKey={(row) => row.project.key}
        columns={[
          {
            key: "desk",
            header: "Desk",
            rowHeader: true,
            sortValue: (row) => row.project.name,
            cell: (row) => (
              <Link href={`/p/${row.project.key}/queue`} className="font-medium hover:underline">
                {row.project.name}
              </Link>
            ),
          },
          { key: "open", header: "Open", align: "right", sortValue: (row) => row.open, cell: (row) => row.open },
          { key: "closed", header: "Closed", align: "right", sortValue: (row) => row.closed, cell: (row) => row.closed },
          {
            key: "breached",
            header: "Breached",
            align: "right",
            sortValue: (row) => row.breached,
            cell: (row) => <span className={row.breached > 0 ? "font-semibold text-destructive" : undefined}>{row.breached}</span>,
          },
        ]}
      />
    </Section>
  );
}
