/** Service desk helpers shared by the help portal and the agent screens (docs/ticketing.md). */
import type { ClientRef, PortalTicketState, QueueItem, QueuePage, QueueView, SlaState, SlaTarget, SupportLevel, WaitingOn } from "@/lib/types";

/** The Badge variants the help desk uses (components/ui/badge.tsx). */
export type BadgeTone = "neutral" | "todo" | "in_progress" | "done" | "warning" | "destructive";

export const SLA_TONE: Record<SlaState, BadgeTone> = {
  none: "neutral",
  on_track: "in_progress",
  at_risk: "warning",
  breached: "destructive",
  met: "done",
  missed: "warning",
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

/**
 * "45 min", "3 h", "2 d": a rough length of time for SLA badges, in whole units.
 *
 * Time that is left is rounded down and time overdue is rounded up, so a badge never shows
 * more time than there is, nor less lateness: 91 minutes left is "1 h", not "2 h".
 */
export function roughDuration(ms: number, rounding: "down" | "up" = "down"): string {
  const whole = rounding === "up" ? Math.ceil : Math.floor;
  const minutes = Math.max(1, whole(Math.abs(ms) / 60_000));
  if (minutes < 60) return `${minutes} min`;
  const hours = whole(minutes / 60);
  if (hours < 48) return `${hours} h`;
  return `${whole(hours / 24)} d`;
}

/**
 * The state of a target at `now`. The server worked it out when it answered; a target whose
 * due time has passed since then is breached, whatever that answer said (the server's own rule).
 */
export function slaStateAt(target: SlaTarget, now: number = Date.now()): SlaState {
  const open = target.state === "on_track" || target.state === "at_risk";
  return open && target.due_at && now > Date.parse(target.due_at) ? "breached" : target.state;
}

/** The short text on an SLA badge, for example "2 h left" or "Overdue by 3 h". */
export function slaText(target: SlaTarget, now: number = Date.now()): string {
  if (target.state === "none" || !target.due_at) return SLA_STATE_LABEL.none;
  const state = slaStateAt(target, now);
  const left = Date.parse(target.due_at) - now;
  if (state === "on_track" || state === "at_risk") {
    return left >= 60_000 ? `${roughDuration(left, "down")} left` : "Due now";
  }
  if (state === "breached") return `Overdue by ${roughDuration(left, "up")}`;
  return SLA_STATE_LABEL[state];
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
  sla_breached: { label: "SLA breached", tone: "destructive" },
};

// --- Sending a new request once --------------------------------------------------------------

/** A form as it was sent, and the id that went with it. */
export type SentForm = { id: string; form: string };

function newRequestId(): string {
  const id = globalThis.crypto?.randomUUID?.();
  // (randomUUID needs HTTPS; without it, the time and two random numbers do.)
  return id ?? `${Date.now().toString(36)}-${Math.random().toString(36).slice(2, 12)}-${Math.random().toString(36).slice(2, 12)}`;
}

/**
 * The request id for a form about to be sent: the same id while the form is the same as the
 * one sent before (a second try of one request), a new id once anything in it has changed.
 */
export function requestIdFor(previous: SentForm | null, form: unknown, make: () => string = newRequestId): SentForm {
  const text = JSON.stringify(form);
  return previous?.form === text ? previous : { id: make(), form: text };
}

// --- The queue's pages ----------------------------------------------------------------------

/**
 * What the pages after the first depend on: the counts and which tickets are on the first
 * page, in order. While this stays the same nothing has moved between pages.
 */
export function queueSignature(first: QueuePage | undefined): string {
  return first ? JSON.stringify([first.counts, first.items.map((item) => item.issue.id)]) : "";
}

/**
 * The first page followed by the pages loaded after it. The first page is the fresher one, so
 * a ticket that it has pushed onto a later page is shown once, where the first page has it.
 */
export function queueRows(first: QueuePage | undefined, later: QueuePage[]): QueueItem[] {
  const seen = new Set<string>();
  const rows: QueueItem[] = [];
  for (const page of first ? [first, ...later] : []) {
    for (const item of page.items) {
      if (seen.has(item.issue.id)) continue;
      seen.add(item.issue.id);
      rows.push(item);
    }
  }
  return rows;
}

// --- The comment box on a ticket: a reply to the requester, or a note for the team ----------

export type ComposerMode = {
  /** The text goes to the team only. */
  internal: boolean;
  /** The text came back from a draft that does not say who it was written for. */
  unknown: boolean;
};

/**
 * Who the text in a ticket's comment box is for. `stored` is the choice kept with the draft
 * (null when none was kept); `restoredText` says that text came back from a saved draft.
 *
 * A draft that says nothing (written before the choice was kept with the text) comes back as
 * an internal note: a reply shown as a note is put right with one click, a note sent as a
 * reply has already reached the customer.
 */
export function composerMode(isTicket: boolean, stored: boolean | null | undefined, restoredText: boolean): ComposerMode {
  if (!isTicket) return { internal: false, unknown: false };
  if (typeof stored === "boolean") return { internal: stored, unknown: false };
  return { internal: restoredText, unknown: restoredText };
}

/** What the comment box says above a draft that came back, so nobody has to guess its mode. */
export function restoredDraftNote(mode: ComposerMode, requesterName: string): string {
  if (mode.unknown) {
    return `This is a draft you had not sent. Planwise does not know who it was for, so it is set to Internal note and ${requesterName} will not see it. Choose "Reply to requester" if it is for them.`;
  }
  return mode.internal
    ? `This is a draft you had not sent. It is an internal note: ${requesterName} will not see it.`
    : `This is a draft you had not sent. It is a reply to ${requesterName}.`;
}

// --- Support operations (docs/support-operations.md) --------------------------------------

export const SUPPORT_LEVELS: SupportLevel[] = ["L1", "L2", "L3"];

/** The value the queue and the time report take for "tickets with no client". */
export const NO_CLIENT = "none";

export function clientName(client: ClientRef | null | undefined): string {
  return client?.name ?? "No client";
}

/** What the people page asks before it moves an account to another client (or to none). */
export function clientChangeQuestion(person: string, from: ClientRef | null | undefined, to: ClientRef | null | undefined): string {
  if (!to) return `Take ${person} out of ${clientName(from)}? Their new requests will have no client.`;
  const move = from ? `Move ${person} from ${from.name} to ${to.name}?` : `Put ${person} in ${to.name}?`;
  return `${move} Their new requests will be filed under ${to.name}.`;
}

/** Monday to Sunday of the week that holds `day` (YYYY-MM-DD). */
export function weekOf(day: string): { from: string; to: string } {
  const [y, m, d] = day.split("-").map(Number);
  const date = new Date(Date.UTC(y, m - 1, d));
  const sinceMonday = (date.getUTCDay() + 6) % 7;
  const monday = new Date(Date.UTC(y, m - 1, d - sinceMonday));
  const sunday = new Date(Date.UTC(y, m - 1, d - sinceMonday + 6));
  return { from: monday.toISOString().slice(0, 10), to: sunday.toISOString().slice(0, 10) };
}

/** Whole days from one YYYY-MM-DD date to another. */
export function daysBetween(from: string, to: string): number {
  return Math.round((Date.parse(`${to}T00:00:00Z`) - Date.parse(`${from}T00:00:00Z`)) / 86_400_000);
}

/** A YYYY-MM-DD value from the address bar, or "" for anything else. */
export function urlDay(value: string): string {
  return /^\d{4}-\d{2}-\d{2}$/.test(value) && !Number.isNaN(Date.parse(`${value}T00:00:00Z`)) ? value : "";
}

/** In the SLA report's address, `from=all` means "no start date". */
export const ALL_DATES = "all";

/**
 * The SLA report's "Due from" as the address has it: no `from` is the last `days` days (a link
 * without it keeps meaning that), `from=all` is no start date ("" here), otherwise the date.
 */
export function dueFrom(param: string, today: string, days: number): string {
  if (param === ALL_DATES) return "";
  if (urlDay(param)) return param;
  const [y, m, d] = today.split("-").map(Number);
  return new Date(Date.UTC(y, m - 1, d - days)).toISOString().slice(0, 10);
}

/** What to write to the address when "Due from" is changed: an emptied field is `all`. */
export function dueFromParam(value: string): string {
  return value || ALL_DATES;
}

/**
 * The time report's dates as the address has them: no dates is the current week, and a link
 * without them keeps meaning that. Once one date is chosen both are written, so that a link
 * to a week stays on that week.
 */
export function timeRange(from: string, to: string, today: string): { from: string; to: string } {
  const week = weekOf(today);
  return { from: urlDay(from) || week.from, to: urlDay(to) || week.to };
}
