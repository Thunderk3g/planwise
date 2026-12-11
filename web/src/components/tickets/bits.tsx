"use client";

import { Badge } from "@/components/ui/badge";
import { useMinuteClock } from "@/lib/clock";
import { formatDateTime } from "@/lib/format";
import {
  SATISFACTION_LABEL,
  SLA_STATE_LABEL,
  SLA_TARGET_LABEL,
  SLA_TONE,
  WAITING_ON_AGENT_LABEL,
  WAITING_ON_PORTAL_LABEL,
  slaStateAt,
  slaText,
  type SlaTargetName,
} from "@/lib/tickets";
import type { SlaTarget, WaitingOn } from "@/lib/types";
import { cn } from "@/lib/utils";

/** "First response: 2 h left", coloured by state; the due time is in the tooltip and for screen readers. */
export function SlaBadge({ name, target, compact = false }: { name: SlaTargetName; target: SlaTarget; compact?: boolean }) {
  const label = SLA_TARGET_LABEL[name];
  const due = target.due_at ? `due ${formatDateTime(target.due_at)}` : "no target";
  // The shared clock: the badge counts down between two refreshes of the list it is in.
  const now = useMinuteClock();
  const text = slaText(target, now);
  const state = slaStateAt(target, now);
  return (
    <Badge tone={SLA_TONE[state]} title={`${label}: ${SLA_STATE_LABEL[state]}, ${due}`}>
      <span className="sr-only">{label}: </span>
      {compact ? null : <span aria-hidden>{label}: </span>}
      {text}
      <span className="sr-only"> ({SLA_STATE_LABEL[state]}, {due})</span>
    </Badge>
  );
}

export function WaitingOnBadge({ waitingOn, audience }: { waitingOn: WaitingOn; audience: "agent" | "portal" }) {
  const labels = audience === "agent" ? WAITING_ON_AGENT_LABEL : WAITING_ON_PORTAL_LABEL;
  const needsAction = audience === "agent" ? waitingOn === "agent" : waitingOn === "requester";
  return <Badge tone={needsAction ? "warn" : "neutral"}>{labels[waitingOn]}</Badge>;
}

/** Read-only stars for a 1-5 satisfaction rating. */
export function Stars({ value, className }: { value: number; className?: string }) {
  return (
    <span className={cn("inline-flex items-center gap-1", className)}>
      <span aria-hidden className="tracking-tight text-amber-500">
        {"★".repeat(value)}
        <span className="text-muted-foreground">{"★".repeat(5 - value)}</span>
      </span>
      <span className="text-sm">
        {value} of 5 <span className="text-muted-foreground">({SATISFACTION_LABEL[value]})</span>
      </span>
    </span>
  );
}
