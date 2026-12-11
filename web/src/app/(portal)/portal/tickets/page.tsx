"use client";

import Link from "next/link";
import { useSearchParams } from "next/navigation";

import { StatusBadge } from "@/components/issue/bits";
import { EmptyState, ErrorState, Loading, PageHeader } from "@/components/page";
import { WaitingOnBadge } from "@/components/tickets/bits";
import { useMyTickets } from "@/components/tickets/portal-data";
import { Button, buttonVariants } from "@/components/ui/button";
import { relativeTime } from "@/lib/format";
import { PORTAL_TICKET_STATES, ticketPath } from "@/lib/tickets";
import type { PortalTicketState } from "@/lib/types";
import { cn } from "@/lib/utils";

export default function MyTicketsPage() {
  const params = useSearchParams();
  const state = (PORTAL_TICKET_STATES.find((s) => s.value === params.get("state"))?.value ?? "open") as PortalTicketState;
  const tickets = useMyTickets(state);

  return (
    <>
      <PageHeader
        title="My tickets"
        description="Requests you raised, newest activity first."
      />
      <nav aria-label="Filter tickets" className="-mx-1 mb-4 flex gap-1 border-b">
        {PORTAL_TICKET_STATES.map((item) => (
          <Link
            key={item.value}
            href={`/portal/tickets?state=${item.value}`}
            aria-current={item.value === state ? "page" : undefined}
            className={cn(
              "whitespace-nowrap border-b-2 border-transparent px-3 py-2 text-sm text-muted-foreground hover:text-foreground",
              item.value === state && "border-primary font-medium text-foreground",
            )}
          >
            {item.label}
          </Link>
        ))}
      </nav>
      {tickets.isPending ? (
        <Loading />
      ) : tickets.error ? (
        <ErrorState error={tickets.error} />
      ) : tickets.data.length === 0 ? (
        <EmptyState
          title={state === "closed" ? "No resolved requests" : state === "open" ? "No open requests" : "No requests yet"}
          action={
            state !== "closed" ? (
              <Link href="/portal" className={buttonVariants({ size: "sm" })}>
                Raise a request
              </Link>
            ) : null
          }
        >
          {state === "open" ? "Everything you raised has been resolved." : null}
        </EmptyState>
      ) : (
        <ul className="flex flex-col divide-y rounded-lg border bg-card">
          {tickets.data.map((ticket) => (
            <li key={ticket.key} className="flex flex-col gap-1.5 px-4 py-3 sm:flex-row sm:items-center sm:gap-4">
              <div className="flex min-w-0 flex-1 flex-col gap-0.5">
                <Link href={ticketPath(ticket.key)} className="font-medium hover:underline">
                  <span className="mr-2 font-mono text-sm text-muted-foreground">{ticket.key}</span>
                  {ticket.title}
                </Link>
                <span className="text-sm text-muted-foreground">
                  {ticket.desk.name}
                  {ticket.request_type ? ` · ${ticket.request_type.name}` : ""} · updated {relativeTime(ticket.updated_at)}
                </span>
              </div>
              <div className="flex flex-wrap items-center gap-2">
                {!ticket.resolved ? <WaitingOnBadge waitingOn={ticket.waiting_on} audience="portal" /> : null}
                <StatusBadge status={ticket.status} />
              </div>
            </li>
          ))}
        </ul>
      )}
      {tickets.hasMore ? (
        <div className="mt-4 flex flex-col items-center gap-2">
          <p className="text-sm text-muted-foreground">
            Showing {tickets.data.length} of {tickets.total} requests.
          </p>
          <Button variant="outline" disabled={tickets.loadingMore} onClick={tickets.loadMore}>
            {tickets.loadingMore ? "Loading…" : "Show more"}
          </Button>
        </div>
      ) : null}
    </>
  );
}
