"use client";

import { CircleCheckIcon, CircleDotIcon, InboxIcon, PlusIcon } from "lucide-react";
import Link from "next/link";
import { useSearchParams } from "next/navigation";

import { StatusBadge } from "@/components/issue/bits";
import { NavTabs } from "@/components/nav-tabs";
import { EmptyState, ErrorState, ListSkeleton, PageHeader } from "@/components/page";
import { WaitingOnBadge } from "@/components/tickets/bits";
import { useMyTickets } from "@/components/tickets/portal-data";
import { Button } from "@/components/ui/button";
import { relativeTime } from "@/lib/format";
import { PORTAL_TICKET_STATES, ticketPath } from "@/lib/tickets";
import type { PortalTicketState } from "@/lib/types";

const EMPTY: Record<PortalTicketState, { title: string; text: string }> = {
  open: { title: "No open requests", text: "Nothing is waiting. When you raise a request, you follow it here." },
  closed: { title: "No resolved requests", text: "Requests show here once they are resolved." },
  all: { title: "No requests yet", text: "When you raise a request, you follow it here." },
};

export default function MyTicketsPage() {
  const params = useSearchParams();
  const state = (PORTAL_TICKET_STATES.find((s) => s.value === params.get("state"))?.value ?? "open") as PortalTicketState;
  const tickets = useMyTickets(state);

  return (
    <>
      <PageHeader title="My tickets" description="Requests you raised, newest activity first." className="mb-3 sm:mb-3" />
      <NavTabs
        label="Filter tickets"
        className="mb-4"
        tabs={PORTAL_TICKET_STATES.map((item) => ({
          href: `/portal/tickets?state=${item.value}`,
          label: item.label,
          current: item.value === state,
        }))}
      />
      {tickets.isPending ? (
        <ListSkeleton rows={4} />
      ) : tickets.error ? (
        <ErrorState error={tickets.error} onRetry={() => void tickets.refetch()} />
      ) : tickets.data.length === 0 ? (
        <EmptyState
          icon={<InboxIcon />}
          title={EMPTY[state].title}
          action={
            state !== "closed" ? (
              <Button asChild>
                <Link href="/portal">
                  <PlusIcon aria-hidden />
                  Raise a request
                </Link>
              </Button>
            ) : null
          }
        >
          {EMPTY[state].text}
        </EmptyState>
      ) : (
        <ul className="flex flex-col divide-y overflow-hidden rounded-lg border bg-card shadow-xs">
          {tickets.data.map((ticket) => {
            const Icon = ticket.resolved ? CircleCheckIcon : CircleDotIcon;
            return (
              // The whole row opens the request: the title's link is stretched over it.
              <li key={ticket.key} className="relative flex items-start gap-3 px-3 py-3 hover:bg-accent/60 has-focus-visible:bg-accent/60 has-focus-visible:ring-[3px] has-focus-visible:ring-ring/50 has-focus-visible:ring-inset sm:px-4">
                <Icon aria-hidden className={ticket.resolved ? "mt-0.5 size-5 shrink-0 text-success" : "mt-0.5 size-5 shrink-0 text-info"} />
                <div className="flex min-w-0 flex-1 flex-col gap-1.5 sm:flex-row sm:items-center sm:gap-4">
                  <div className="flex min-w-0 flex-1 flex-col gap-0.5">
                    <Link
                      href={ticketPath(ticket.key)}
                      className="font-medium break-words outline-none after:absolute after:inset-0 hover:underline"
                    >
                      {ticket.title}
                    </Link>
                    <span className="text-sm text-muted-foreground">
                      <span className="font-mono text-xs">{ticket.key}</span> · {ticket.desk.name}
                      {ticket.request_type ? ` · ${ticket.request_type.name}` : ""} · updated {relativeTime(ticket.updated_at)}
                    </span>
                  </div>
                  <div className="flex flex-wrap items-center gap-1.5">
                    {!ticket.resolved ? <WaitingOnBadge waitingOn={ticket.waiting_on} audience="portal" /> : null}
                    <StatusBadge status={ticket.status} />
                  </div>
                </div>
              </li>
            );
          })}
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
