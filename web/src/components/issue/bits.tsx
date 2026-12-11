import Link from "next/link";

import { Badge } from "@/components/ui/badge";
import { formatDueDate } from "@/lib/format";
import { LABEL_COLORS, PRIORITIES, TYPES, isOverdue } from "@/lib/issues";
import type { Assignee, Category, IssueType, Label, StatusRef } from "@/lib/types";
import { cn } from "@/lib/utils";

export function StatusBadge({ status }: { status: Pick<StatusRef, "name" | "category"> }) {
  return <Badge tone={status.category}>{status.name}</Badge>;
}

export function TypeIcon({ type, className }: { type: IssueType; className?: string }) {
  const item = TYPES.find((t) => t.value === type) ?? TYPES[0];
  return (
    <span title={item.label} aria-label={item.label} role="img" className={cn("inline-block w-5 text-center", className)}>
      {item.symbol}
    </span>
  );
}

export function PriorityIcon({ priority }: { priority: number }) {
  const item = PRIORITIES.find((p) => p.value === priority) ?? PRIORITIES[2];
  return (
    <span
      title={`${item.label} priority`}
      aria-label={`${item.label} priority`}
      role="img"
      className={cn(
        "inline-block w-5 text-center font-bold",
        priority <= 2 ? "text-danger" : priority >= 4 ? "text-muted-foreground" : "text-amber-600",
      )}
    >
      {item.symbol}
    </span>
  );
}

export function LabelChip({ label }: { label: Label }) {
  return (
    <span className={cn("inline-flex rounded px-1.5 py-0.5 text-xs font-medium", LABEL_COLORS[label.color] ?? LABEL_COLORS.gray)}>
      {label.name}
    </span>
  );
}

export function initials(name: string) {
  return name
    .split(/\s+/)
    .map((part) => part[0])
    .join("")
    .slice(0, 2)
    .toUpperCase();
}

export function Avatar({ name, className }: { name: string; className?: string }) {
  return (
    <span
      aria-hidden
      className={cn(
        "inline-flex h-6 w-6 shrink-0 items-center justify-center rounded-full bg-muted text-[10px] font-semibold",
        className,
      )}
    >
      {initials(name)}
    </span>
  );
}

export function Person({ person, empty = "Unassigned" }: { person: Assignee | null; empty?: string }) {
  if (!person) return <span className="text-muted-foreground">{empty}</span>;
  return (
    <span className="inline-flex items-center gap-1.5">
      <Avatar name={person.display_name} />
      <span>
        {person.display_name}
        {person.is_member === false || person.is_active === false ? (
          <span className="text-muted-foreground"> (no longer a member)</span>
        ) : null}
      </span>
    </span>
  );
}

export function DueDate({ due, category }: { due: string | null; category: Category }) {
  if (!due) return null;
  const overdue = isOverdue(due, category);
  return (
    <span className={cn("whitespace-nowrap", overdue && "font-medium text-danger")}>
      {overdue ? "Overdue · " : ""}
      {formatDueDate(due)}
    </span>
  );
}

export function IssueLink({ issueKey, children, className }: { issueKey: string; children?: React.ReactNode; className?: string }) {
  return (
    <Link href={`/i/${issueKey}`} className={cn("hover:underline", className)}>
      {children ?? issueKey}
    </Link>
  );
}

/** Sanitised on the server (architecture.md 4.5). */
export function Markdown({ html, className }: { html: string; className?: string }) {
  if (!html) return <p className="text-muted-foreground">Nothing written yet.</p>;
  return <div className={cn("markdown", className)} dangerouslySetInnerHTML={{ __html: html }} />;
}
