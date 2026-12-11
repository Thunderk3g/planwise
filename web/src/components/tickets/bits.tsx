import { StarIcon } from "lucide-react";

import type { FieldControlProps } from "@/components/form";
import { Badge } from "@/components/ui/badge";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import { formatDateTime } from "@/lib/format";
import {
  SATISFACTION_LABEL,
  SLA_STATE_LABEL,
  SLA_TARGET_LABEL,
  SLA_TONE,
  SUPPORT_LEVELS,
  WAITING_ON_AGENT_LABEL,
  WAITING_ON_PORTAL_LABEL,
  slaText,
  type SlaTargetName,
} from "@/lib/tickets";
import type { SlaTarget, SupportLevel, WaitingOn } from "@/lib/types";
import { cn } from "@/lib/utils";

/** "First response: 2 h left", coloured by state; the due time is in the tooltip and for screen readers. */
export function SlaBadge({ name, target, compact = false }: { name: SlaTargetName; target: SlaTarget; compact?: boolean }) {
  const label = SLA_TARGET_LABEL[name];
  const due = target.due_at ? `due ${formatDateTime(target.due_at)}` : "no target";
  const text = slaText(target);
  return (
    <Badge variant={SLA_TONE[target.state]} title={`${label}: ${SLA_STATE_LABEL[target.state]}, ${due}`}>
      <span className="sr-only">{label}: </span>
      {compact ? null : <span aria-hidden>{label}: </span>}
      {text}
      <span className="sr-only"> ({SLA_STATE_LABEL[target.state]}, {due})</span>
    </Badge>
  );
}

export function WaitingOnBadge({ waitingOn, audience, className }: { waitingOn: WaitingOn; audience: "agent" | "portal"; className?: string }) {
  const labels = audience === "agent" ? WAITING_ON_AGENT_LABEL : WAITING_ON_PORTAL_LABEL;
  const needsAction = audience === "agent" ? waitingOn === "agent" : waitingOn === "requester";
  return (
    <Badge variant={needsAction ? "warning" : "neutral"} className={className}>
      {labels[waitingOn]}
    </Badge>
  );
}

/** "L2": the support level of a ticket, as a plain label (it is a fact, not a status). */
export function LevelBadge({ level, className }: { level: SupportLevel; className?: string }) {
  return (
    <Badge variant="outline" title={`Support level ${level}`} className={className}>
      <span className="sr-only">Level </span>
      {level}
    </Badge>
  );
}

/** Choose L1, L2 or L3. Spread a Field's props on it, or give it an aria-label. */
export function LevelSelect({
  value,
  onChange,
  disabled,
  size,
  ...trigger
}: Partial<FieldControlProps> & {
  value: SupportLevel;
  onChange: (level: SupportLevel) => void;
  disabled?: boolean;
  size?: "sm" | "default";
  "aria-label"?: string;
}) {
  return (
    <Select value={value} disabled={disabled} onValueChange={(next) => onChange(next as SupportLevel)}>
      <SelectTrigger {...trigger} size={size} className="w-full">
        <SelectValue />
      </SelectTrigger>
      <SelectContent>
        {SUPPORT_LEVELS.map((level) => (
          <SelectItem key={level} value={level}>
            {level}
          </SelectItem>
        ))}
      </SelectContent>
    </Select>
  );
}

/** Read-only stars for a 1-5 satisfaction rating: the stars are decoration, the words say it. */
export function Stars({ value, className }: { value: number; className?: string }) {
  return (
    <span className={cn("inline-flex flex-wrap items-center gap-x-1.5 gap-y-0.5", className)}>
      <span aria-hidden className="inline-flex gap-px">
        {[1, 2, 3, 4, 5].map((n) => (
          <StarIcon key={n} className={cn("size-4", n <= value ? "fill-current text-warning" : "text-muted-foreground/50")} />
        ))}
      </span>
      <span className="text-sm">
        {value} of 5 <span className="text-muted-foreground">({SATISFACTION_LABEL[value]})</span>
      </span>
    </span>
  );
}
