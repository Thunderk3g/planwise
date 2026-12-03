import Link from "next/link";

import { colourFor } from "@/components/project/avatar";
import { Badge } from "@/components/ui/badge";
import { formatDueDate } from "@/lib/format";
import { LABEL_COLORS, PRIORITIES, TYPES, isOverdue } from "@/lib/issues";
import type { Assignee, Category, IssueType, Label, StatusRef } from "@/lib/types";
import { cn } from "@/lib/utils";

export function StatusBadge({ status }: { status: StatusRef }) {
  return <Badge tone={status.category}>{status.name}</Badge>;
}

const TYPE_ICON: Record<IssueType, { colour: string; mark: React.ReactNode }> = {
  task: { colour: "#4c9aff", mark: <path d="M4.5 8.2l2.3 2.3 4.7-5" /> },
  bug: { colour: "#e2483d", mark: <circle cx="8" cy="8" r="2.6" fill="#fff" stroke="none" /> },
  story: { colour: "#4bae6c", mark: <path d="M5.5 4.2h5v7.6L8 9.6l-2.5 2.2z" fill="#fff" stroke="none" /> },
  epic: { colour: "#8270db", mark: <path d="M8.8 3.5L5 8.6h2.6l-.4 3.9L11 7.4H8.4z" fill="#fff" stroke="none" /> },
};

/** A small coloured square per type: blue tick for a task, red dot for a bug, and so on. */
export function TypeIcon({ type, className }: { type: IssueType; className?: string }) {
  const item = TYPES.find((t) => t.value === type) ?? TYPES[0];
  const icon = TYPE_ICON[item.value] ?? TYPE_ICON.task;
  return (
    <span title={item.label} aria-label={item.label} role="img" className={cn("inline-flex w-5 shrink-0 justify-center align-middle", className)}>
      <svg viewBox="0 0 16 16" className="size-4" aria-hidden>
        <rect width="16" height="16" rx="3" fill={icon.colour} />
        <g fill="none" stroke="#fff" strokeWidth="1.8" strokeLinecap="round" strokeLinejoin="round">
          {icon.mark}
        </g>
      </svg>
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
        "inline-flex h-6 w-6 shrink-0 items-center justify-center rounded-full text-[10px] font-semibold text-white",
        className,
      )}
      style={{ backgroundColor: colourFor(name) }}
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
