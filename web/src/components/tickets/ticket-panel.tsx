import type { ReactNode } from "react";

import { SlaBadge, Stars, WaitingOnBadge } from "@/components/tickets/bits";
import { formatDateTime } from "@/lib/format";
import type { Category, Ticket } from "@/lib/types";

/** On a ticket's issue page: who raised it, SLA targets and how it was rated. */
export function TicketPanel({ ticket, category }: { ticket: Ticket; category: Category }) {
  return (
    <section aria-labelledby="ticket-heading" className="flex flex-col gap-3 rounded-lg border border-blue-300 bg-blue-50/50 p-4 text-sm dark:border-blue-800 dark:bg-blue-950/30">
      <div className="flex items-center justify-between gap-2">
        <h2 id="ticket-heading" className="font-semibold">
          Help desk ticket
        </h2>
        {category !== "done" ? <WaitingOnBadge waitingOn={ticket.waiting_on} audience="agent" /> : null}
      </div>
      <Row label="Requester">
        <span className="font-medium">{ticket.requester.display_name}</span>{" "}
        <a href={`mailto:${ticket.requester.email}`} className="block truncate text-muted-foreground hover:underline">
          {ticket.requester.email}
        </a>
      </Row>
      <Row label="Request type">{ticket.request_type?.name ?? <span className="text-muted-foreground">None</span>}</Row>
      <Row label="First response">
        <div className="flex flex-col items-start gap-1">
          <SlaBadge name="first_response" target={ticket.first_response} compact />
          {ticket.first_responded_at ? (
            <span className="text-muted-foreground">Answered {formatDateTime(ticket.first_responded_at)}</span>
          ) : ticket.first_response.due_at ? (
            <span className="text-muted-foreground">Due {formatDateTime(ticket.first_response.due_at)}</span>
          ) : null}
        </div>
      </Row>
      <Row label="Resolution">
        <div className="flex flex-col items-start gap-1">
          <SlaBadge name="resolution" target={ticket.resolution} compact />
          {ticket.resolution.due_at ? <span className="text-muted-foreground">Due {formatDateTime(ticket.resolution.due_at)}</span> : null}
        </div>
      </Row>
      {ticket.satisfaction !== null ? (
        <Row label="Satisfaction">
          <Stars value={ticket.satisfaction} />
          {ticket.satisfaction_comment ? <p className="mt-1 whitespace-pre-wrap text-muted-foreground">“{ticket.satisfaction_comment}”</p> : null}
        </Row>
      ) : null}
      <p className="text-xs text-muted-foreground">
        Replies reach the requester by notification. Internal notes stay inside the team.
      </p>
    </section>
  );
}

function Row({ label, children }: { label: string; children: ReactNode }) {
  return (
    <div className="flex flex-col gap-0.5">
      <span className="text-xs font-medium uppercase tracking-wide text-muted-foreground">{label}</span>
      <div>{children}</div>
    </div>
  );
}
