"use client";

/** Support overview: tickets by client, status and desk (docs/support-operations.md 5). */
import { useQueries } from "@tanstack/react-query";
import Link from "next/link";
import { Fragment, useState } from "react";

import { IssueLink, Person, StatusBadge } from "@/components/issue/bits";
import { EmptyState, ErrorState, Loading } from "@/components/page";
import { DateFilter, NumberCell, Stat, useDesks, useOverview, type Desk } from "@/components/support/shared";
import { SlaBadge } from "@/components/tickets/bits";
import { Alert } from "@/components/ui/alert";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import { apiGet } from "@/lib/api";
import { NO_CLIENT, SUPPORT_LEVELS, clientName } from "@/lib/tickets";
import type { ClientRef, QueuePage, SupportOverview, TicketCounts } from "@/lib/types";

export function OverviewTab() {
  const [from, setFrom] = useState("");
  const [to, setTo] = useState("");
  const badRange = !!from && !!to && from > to;
  const overview = useOverview(from, to, !badRange);

  return (
    <div className="flex flex-col gap-4">
      <div className="flex flex-wrap items-end gap-3">
        <DateFilter label="Raised from" value={from} max={to} onChange={setFrom} />
        <DateFilter label="Raised to" value={to} min={from} onChange={setTo} />
        {from || to ? (
          <Button
            variant="ghost"
            size="sm"
            onClick={() => {
              setFrom("");
              setTo("");
            }}
          >
            All dates
          </Button>
        ) : null}
        <p className="text-sm text-muted-foreground">
          {from || to ? "Tickets raised in these dates" : "Every ticket"} on the service desks you can see.
        </p>
      </div>
      {badRange ? (
        <Alert tone="warn">The start date is after the end date.</Alert>
      ) : overview.isPending ? (
        <Loading />
      ) : overview.error ? (
        <ErrorState error={overview.error} />
      ) : (
        <OverviewBody data={overview.data} />
      )}
    </div>
  );
}

function OverviewBody({ data }: { data: SupportOverview }) {
  const total = data.totals.open + data.totals.closed;
  return (
    <>
      <div className="flex flex-wrap gap-3">
        <Stat label="Open" value={data.totals.open} />
        <Stat label="Closed" value={data.totals.closed} />
        <Stat label="Missed an SLA target" value={data.totals.breached} tone={data.totals.breached ? "danger" : undefined} />
      </div>
      {total === 0 ? (
        <EmptyState title="No tickets">No tickets were raised on the service desks you can see in these dates.</EmptyState>
      ) : (
        <>
          <ByClient rows={data.by_client} />
          <div className="grid gap-4 lg:grid-cols-2">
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
      {counts.breached ? <span className="font-medium text-danger">{counts.breached} breached</span> : null}
    </span>
  );
}

function ByClient({ rows }: { rows: SupportOverview["by_client"] }) {
  const [open, setOpen] = useState<string | null>(null);
  return (
    <Card>
      <CardHeader>
        <CardTitle>By client</CardTitle>
        <p className="text-sm text-muted-foreground">
          Breached counts tickets that missed a target or are past due. Choose a client to see its open tickets.
        </p>
      </CardHeader>
      <CardContent className="overflow-x-auto">
        <table className="w-full text-left text-sm">
          <caption className="sr-only">Tickets by client, most open first</caption>
          <thead className="text-muted-foreground">
            <tr className="border-b">
              <th scope="col" className="py-2 pr-3 font-medium">Client</th>
              <th scope="col" className="px-3 py-2 text-right font-medium">Open</th>
              <th scope="col" className="px-3 py-2 text-right font-medium">Closed</th>
              <th scope="col" className="px-3 py-2 text-right font-medium">Breached</th>
              {SUPPORT_LEVELS.map((level) => (
                <th key={level} scope="col" className="px-3 py-2 font-medium">
                  {level}
                </th>
              ))}
            </tr>
          </thead>
          <tbody>
            {rows.map((row) => {
              const id = clientParam(row.client);
              const expanded = open === id;
              return (
                <Fragment key={id}>
                  <tr className="border-b align-top last:border-0">
                    <th scope="row" className="py-2 pr-3 font-normal">
                      <button
                        type="button"
                        aria-expanded={expanded}
                        aria-controls={`client-tickets-${id}`}
                        className="text-left font-medium underline-offset-4 hover:underline"
                        onClick={() => setOpen(expanded ? null : id)}
                      >
                        <span aria-hidden className="mr-1 inline-block w-3 text-muted-foreground">
                          {expanded ? "▾" : "▸"}
                        </span>
                        {clientName(row.client)}
                      </button>
                    </th>
                    <NumberCell value={row.open} />
                    <NumberCell value={row.closed} />
                    <NumberCell value={row.breached} danger={row.breached > 0} />
                    {SUPPORT_LEVELS.map((level) => (
                      <td key={level} className="px-3 py-2">
                        <LevelCounts counts={row.by_level?.[level]} />
                      </td>
                    ))}
                  </tr>
                  {expanded ? (
                    <tr id={`client-tickets-${id}`} className="border-b bg-muted/30">
                      <td colSpan={4 + SUPPORT_LEVELS.length} className="px-3 py-3">
                        <ClientTickets client={row.client} />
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

/** The client's open tickets on each desk, from the desks' queues. */
function ClientTickets({ client }: { client: ClientRef | null }) {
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
    <div className="flex flex-col gap-3">
      <h3 className="font-semibold">Open tickets for {clientName(client)}</h3>
      {withTickets.map(({ desk, query }) => (
        <DeskTickets key={desk.key} desk={desk} clientId={clientId} page={query.data} error={query.error} />
      ))}
      {loading ? <Loading label="Loading the desks’ queues…" /> : withTickets.length === 0 ? (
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

function DeskTickets({ desk, clientId, page, error }: { desk: Desk; clientId: string; page?: QueuePage; error: unknown }) {
  const more = !!page?.next_cursor;
  return (
    <section aria-label={`${desk.name} tickets`} className="flex flex-col gap-1.5">
      <div className="flex flex-wrap items-baseline justify-between gap-2">
        <h4 className="text-sm font-medium">{desk.name}</h4>
        <Link className="text-sm underline" href={`/p/${desk.key}/queue?client_id=${encodeURIComponent(clientId)}`}>
          {more ? "See all in the queue" : "Open in the queue"}
        </Link>
      </div>
      {error ? (
        <ErrorState error={error} />
      ) : (
        <ul className="flex flex-col divide-y rounded-md border bg-background">
          {page?.items.map(({ issue, ticket }) => (
            <li key={issue.id} className="flex flex-wrap items-center gap-x-3 gap-y-1 px-3 py-2 text-sm">
              <span className="font-mono text-muted-foreground">{issue.key}</span>
              <IssueLink issueKey={issue.key} className="min-w-0 flex-1 font-medium">
                {issue.title}
              </IssueLink>
              <Badge>{ticket.level}</Badge>
              <StatusBadge status={issue.status} />
              <SlaBadge name="first_response" target={ticket.first_response} compact />
              <SlaBadge name="resolution" target={ticket.resolution} compact />
              <span className="w-36 truncate">
                <Person person={issue.assignee} />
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
    <Card>
      <CardHeader>
        <CardTitle>By status</CardTitle>
      </CardHeader>
      <CardContent>
        <table className="w-full text-left text-sm">
          <caption className="sr-only">Tickets by status</caption>
          <thead className="text-muted-foreground">
            <tr className="border-b">
              <th scope="col" className="py-2 pr-3 font-medium">Status</th>
              <th scope="col" className="px-3 py-2 text-right font-medium">Tickets</th>
            </tr>
          </thead>
          <tbody>
            {rows.map((row) => (
              <tr key={`${row.category}-${row.name}`} className="border-b last:border-0">
                <td className="py-2 pr-3">
                  <StatusBadge status={row} />
                </td>
                <NumberCell value={row.count} />
              </tr>
            ))}
          </tbody>
        </table>
      </CardContent>
    </Card>
  );
}

function ByDesk({ rows }: { rows: SupportOverview["by_desk"] }) {
  return (
    <Card>
      <CardHeader>
        <CardTitle>By desk</CardTitle>
      </CardHeader>
      <CardContent className="overflow-x-auto">
        <table className="w-full text-left text-sm">
          <caption className="sr-only">Tickets by service desk</caption>
          <thead className="text-muted-foreground">
            <tr className="border-b">
              <th scope="col" className="py-2 pr-3 font-medium">Desk</th>
              <th scope="col" className="px-3 py-2 text-right font-medium">Open</th>
              <th scope="col" className="px-3 py-2 text-right font-medium">Closed</th>
              <th scope="col" className="px-3 py-2 text-right font-medium">Breached</th>
            </tr>
          </thead>
          <tbody>
            {rows.map((row) => (
              <tr key={row.project.key} className="border-b last:border-0">
                <td className="py-2 pr-3">
                  <Link href={`/p/${row.project.key}/queue`} className="font-medium underline-offset-4 hover:underline">
                    {row.project.name}
                  </Link>
                </td>
                <NumberCell value={row.open} />
                <NumberCell value={row.closed} />
                <NumberCell value={row.breached} danger={row.breached > 0} />
              </tr>
            ))}
          </tbody>
        </table>
      </CardContent>
    </Card>
  );
}
