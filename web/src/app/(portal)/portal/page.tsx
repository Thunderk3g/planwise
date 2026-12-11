"use client";

import { LifeBuoyIcon, TicketIcon } from "lucide-react";
import Link from "next/link";

import { Markdown } from "@/components/issue/bits";
import { CardGridSkeleton, EmptyState, ErrorState, PageHeader, Section } from "@/components/page";
import { RequestTypeCards } from "@/components/tickets/portal-bits";
import { useDesks, useMyTickets } from "@/components/tickets/portal-data";
import { useMe } from "@/components/session";
import { Alert } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { ticketPath } from "@/lib/tickets";
import type { PortalDesk } from "@/lib/types";

export default function PortalHomePage() {
  const me = useMe();
  const desks = useDesks();
  const open = useMyTickets("open");
  // Every open request, not only the ones on the first page of the list.
  const openCount = open.total ?? 0;
  const waiting = (open.data ?? []).filter((ticket) => ticket.waiting_on === "requester");

  return (
    <>
      <PageHeader
        title={`How can we help, ${me.user.display_name.split(/\s+/)[0]}?`}
        description="Choose what you need help with. You can follow every request you raise under My tickets."
        actions={
          openCount ? (
            <Button asChild variant="outline">
              <Link href="/portal/tickets">
                <TicketIcon aria-hidden />
                {openCount} open request{openCount > 1 ? "s" : ""}
              </Link>
            </Button>
          ) : null
        }
      />
      <div className="flex flex-col gap-6">
        {waiting.length ? (
          <Alert variant="warning">
            {waiting.length === 1 ? (
              <>
                The team asked you something about “{waiting[0].title}” and is waiting for your answer.{" "}
                <Link href={ticketPath(waiting[0].key)} className="font-medium underline">
                  Open the request
                </Link>
              </>
            ) : (
              <>
                The team is waiting for your answer on {waiting.length} requests.{" "}
                <Link href="/portal/tickets" className="font-medium underline">
                  See them in My tickets
                </Link>
              </>
            )}
          </Alert>
        ) : null}
        {desks.isPending ? (
          <CardGridSkeleton cards={3} />
        ) : desks.error ? (
          <ErrorState error={desks.error} onRetry={() => void desks.refetch()} />
        ) : desks.data.length === 0 ? (
          <EmptyState icon={<LifeBuoyIcon />} title="No help desks yet">
            No team takes requests through the portal yet. Ask your Planwise admin which team to contact.
          </EmptyState>
        ) : (
          desks.data.map((desk) => <DeskSection key={desk.key} desk={desk} />)
        )}
      </div>
    </>
  );
}

/** One team that takes requests: its name, what it says about itself, and its kinds of request as cards. */
function DeskSection({ desk }: { desk: PortalDesk }) {
  const headingId = `desk-${desk.key}`;
  return (
    <Section id={headingId} title={desk.name}>
      {desk.portal_intro_html ? <Markdown html={desk.portal_intro_html} className="max-w-3xl text-sm text-muted-foreground" /> : null}
      <RequestTypeCards desk={desk} labelledBy={headingId} />
    </Section>
  );
}
