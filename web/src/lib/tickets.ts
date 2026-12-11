/** Service desk helpers shared by the help portal and the agent screens (docs/ticketing.md). */
import type { PortalTicketState, QueueView, SlaState, SlaTarget, WaitingOn } from "@/lib/types";

export type BadgeTone = "neutral" | "todo" | "in_progress" | "done" | "warn" | "danger";

export const SLA_TONE: Record<SlaState, BadgeTone> = {
  none: "neutral",
  on_track: "in_progress",
  at_risk: "warn",
  breached: "danger",
  met: "done",
  missed: "warn",
};

export const SLA_STATE_LABEL: Record<SlaState, string> = {
  none: "No target",
  on_track: "On track",
  at_risk: "At risk",
  breached: "Breached",
  met: "Met",
  missed: "Met late",
};

export const SLA_TARGET_LABEL = { first_response: "First response", resolution: "Resolution" } as const;
export type SlaTargetName = keyof typeof SLA_TARGET_LABEL;

/** "45 min", "3 h", "2 d": a rough length of time for SLA badges. */
export function roughDuration(ms: number): string {
  const minutes = Math.max(1, Math.round(Math.abs(ms) / 60_000));
  if (minutes < 60) return `${minutes} min`;
  const hours = Math.round(minutes / 60);
  if (hours < 48) return `${hours} h`;
  return `${Math.round(hours / 24)} d`;
}

/** The short text on an SLA badge, for example "2 h left" or "Overdue by 3 h". */
export function slaText(target: SlaTarget, now: number = Date.now()): string {
  if (target.state === "none" || !target.due_at) return SLA_STATE_LABEL.none;
  const left = Date.parse(target.due_at) - now;
  if (target.state === "on_track" || target.state === "at_risk") {
    return left > 0 ? `${roughDuration(left)} left` : "Due now";
  }
  if (target.state === "breached") return `Overdue by ${roughDuration(left)}`;
  return SLA_STATE_LABEL[target.state];
}

/** Agents' wording: who has the next move. */
export const WAITING_ON_AGENT_LABEL: Record<WaitingOn, string> = {
  agent: "Waiting on us",
  requester: "Waiting on requester",
};

/** Requesters' wording. */
export const WAITING_ON_PORTAL_LABEL: Record<WaitingOn, string> = {
  agent: "With the support team",
  requester: "Waiting for your reply",
};

export const QUEUE_VIEWS: { value: QueueView; label: string }[] = [
  { value: "open", label: "All open" },
  { value: "unassigned", label: "Unassigned" },
  { value: "mine", label: "Assigned to me" },
  { value: "breached", label: "SLA breached" },
  { value: "waiting_on_requester", label: "Waiting on requester" },
  { value: "resolved", label: "Resolved" },
];

export const PORTAL_TICKET_STATES: { value: PortalTicketState; label: string }[] = [
  { value: "open", label: "Open" },
  { value: "closed", label: "Resolved" },
  { value: "all", label: "All" },
];

export const SATISFACTION_LABEL: Record<number, string> = {
  1: "Very unhappy",
  2: "Unhappy",
  3: "Okay",
  4: "Happy",
  5: "Very happy",
};

export function portalAttachmentUrl(id: string): string {
  return `/api/v1/portal/attachments/${encodeURIComponent(id)}/content`;
}

export function ticketPath(issueKey: string): string {
  return `/portal/t/${encodeURIComponent(issueKey)}`;
}

/** Notification kinds from the service desk, with a short tag shown next to the text. */
export const TICKET_NOTIFICATION_TAG: Record<string, { label: string; tone: BadgeTone }> = {
  ticket_created: { label: "New ticket", tone: "in_progress" },
  ticket_reply: { label: "Reply", tone: "done" },
  ticket_status: { label: "Ticket update", tone: "neutral" },
  sla_breached: { label: "SLA breached", tone: "danger" },
};
