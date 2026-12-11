/**
 * The small pieces every list, card and page uses to show an item: its status, type,
 * priority, labels, people and due date. One meaning, one look, everywhere (web/UI.md,
 * "Status and priority").
 */
import { ChevronDownIcon, ChevronUpIcon, ChevronsDownIcon, ChevronsUpIcon, EqualIcon, type LucideIcon } from "lucide-react";
import Link from "next/link";

import { colourFor } from "@/components/project/avatar";
import { initials } from "@/components/user-avatar";
import { Badge } from "@/components/ui/badge";
import { formatDueDate } from "@/lib/format";
import { LABEL_COLORS, PRIORITIES, TYPES, isOverdue } from "@/lib/issues";
import type { Assignee, Category, IssueType, Label, Recurrence, StatusRef } from "@/lib/types";
import { cn } from "@/lib/utils";

/**
 * A status as a lozenge. The colour comes from the status's category, never from its name:
 * grey = not started, blue = in progress, green = done.
 */
export function StatusBadge({ status, className }: { status: Pick<StatusRef, "name" | "category">; className?: string }) {
  return (
    <Badge variant={status.category} className={className}>
      {status.name}
    </Badge>
  );
}

const CATEGORY_DOT: Record<Category, string> = {
  todo: "bg-[#8590a2]",
  in_progress: "bg-info",
  done: "bg-success",
};

/** The category colour as a dot, for a status inside a menu or select where a lozenge is too loud. */
export function StatusDot({ category, className }: { category: Category; className?: string }) {
  return <span aria-hidden className={cn("inline-block size-2.5 shrink-0 rounded-full", CATEGORY_DOT[category], className)} />;
}

const TYPE_ICON: Record<IssueType, { colour: string; mark: React.ReactNode }> = {
  // Three lines, like a to-do list. A tick made open tasks look finished (O-01).
  task: { colour: "#4c9aff", mark: <path d="M4.5 5h7M4.5 8h7M4.5 11h4.5" /> },
  bug: { colour: "#e2483d", mark: <circle cx="8" cy="8" r="2.6" fill="#fff" stroke="none" /> },
  story: { colour: "#4bae6c", mark: <path d="M5.5 4.2h5v7.6L8 9.6l-2.5 2.2z" fill="#fff" stroke="none" /> },
  epic: { colour: "#8270db", mark: <path d="M8.8 3.5L5 8.6h2.6l-.4 3.9L11 7.4H8.4z" fill="#fff" stroke="none" /> },
};

const EVERY = { day: "daily", week: "weekly", month: "monthly" } as const;

/** "Repeats daily", "Repeats every 2 weeks". */
export function repeatShort(rule: Recurrence): string {
  return rule.interval === 1 ? `Repeats ${EVERY[rule.unit]}` : `Repeats every ${rule.interval} ${rule.unit}s`;
}

/**
 * The line a repeating card carries, so the next occurrence is not taken for the finished
 * one (B-01): "Repeats daily · next occurrence of HRIS-19".
 */
export function RepeatLine({ recurrence, repeatOf }: { recurrence: Recurrence | null; repeatOf: string | null }) {
  if (!recurrence && !repeatOf) return null;
  return (
    <span className="flex min-w-0 items-center gap-1 text-xs text-muted-foreground">
      {recurrence ? <RepeatIcon recurrence={recurrence} /> : <span aria-hidden>↻</span>}
      <span className="truncate" title={repeatOf ? `The next occurrence of ${repeatOf}, which is done` : undefined}>
        {recurrence ? repeatShort(recurrence) : "Last of its repeats"}
        {repeatOf ? " · next occurrence" : ""}
      </span>
    </span>
  );
}

export function repeatText(rule: Recurrence): string {
  const unit = rule.interval === 1 ? rule.unit : `${rule.interval} ${rule.unit}s`;
  const left = rule.remaining === null ? "" : `, ${rule.remaining} more time${rule.remaining === 1 ? "" : "s"}`;
  return `Repeats every ${unit}${left}. Finishing it creates the next copy.`;
}

/** Shown on repeating items, so a new copy appearing in To Do is not a surprise (B-01). */
export function RepeatIcon({ recurrence, className }: { recurrence: Recurrence | null | undefined; className?: string }) {
  if (!recurrence) return null;
  const text = repeatText(recurrence);
  return (
    <span title={text} aria-label={text} role="img" className={cn("inline-flex shrink-0 text-muted-foreground", className)}>
      <svg viewBox="0 0 16 16" className="size-3.5" aria-hidden fill="none" stroke="currentColor" strokeWidth="1.6" strokeLinecap="round" strokeLinejoin="round">
        <path d="M12.5 6.5A4.8 4.8 0 0 0 3.6 5.2M3.5 9.5a4.8 4.8 0 0 0 8.9 1.3" />
        <path d="M3.4 2.6v2.8h2.8M12.6 13.4v-2.8H9.8" />
      </svg>
    </span>
  );
}

/**
 * A small coloured square per type: blue lines for a task, red dot for a bug, and so on.
 * `decorative` hides it from screen readers, for when the type's name is written next to it.
 */
export function TypeIcon({ type, className, decorative = false }: { type: IssueType; className?: string; decorative?: boolean }) {
  const item = TYPES.find((t) => t.value === type) ?? TYPES[0];
  const icon = TYPE_ICON[item.value] ?? TYPE_ICON.task;
  return (
    <span
      {...(decorative ? { "aria-hidden": true } : { title: item.label, "aria-label": item.label, role: "img" })}
      className={cn("inline-flex w-5 shrink-0 justify-center align-middle", className)}
    >
      <svg viewBox="0 0 16 16" className="size-4" aria-hidden>
        <rect width="16" height="16" rx="3" fill={icon.colour} />
        <g fill="none" stroke="#fff" strokeWidth="1.8" strokeLinecap="round" strokeLinejoin="round">
          {icon.mark}
        </g>
      </svg>
    </span>
  );
}

/** Priority as an arrow: up and red is urgent, level and amber is normal, down and grey can wait. */
const PRIORITY_ICON: Record<number, { icon: LucideIcon; colour: string }> = {
  1: { icon: ChevronsUpIcon, colour: "text-destructive" },
  2: { icon: ChevronUpIcon, colour: "text-destructive" },
  3: { icon: EqualIcon, colour: "text-warning" },
  4: { icon: ChevronDownIcon, colour: "text-muted-foreground" },
  5: { icon: ChevronsDownIcon, colour: "text-muted-foreground" },
};

/** `decorative` hides it from screen readers, for when the priority is written next to it. */
export function PriorityIcon({ priority, className, decorative = false }: { priority: number; className?: string; decorative?: boolean }) {
  const item = PRIORITIES.find((p) => p.value === priority) ?? PRIORITIES[2];
  const { icon: Icon, colour } = PRIORITY_ICON[item.value] ?? PRIORITY_ICON[3];
  return (
    <span
      {...(decorative ? { "aria-hidden": true } : { title: `${item.label} priority`, "aria-label": `${item.label} priority`, role: "img" })}
      className={cn("inline-flex w-5 shrink-0 justify-center align-middle", colour, className)}
    >
      <Icon aria-hidden className={cn("size-4 stroke-[2.5]", colour)} />
    </span>
  );
}

/** The arrow and the word: "↑ High". For a priority shown as a value rather than chosen. */
export function PriorityLabel({ priority, className }: { priority: number; className?: string }) {
  const item = PRIORITIES.find((p) => p.value === priority) ?? PRIORITIES[2];
  return (
    <span className={cn("inline-flex items-center gap-1", className)}>
      <PriorityIcon priority={priority} decorative />
      {item.label}
    </span>
  );
}

/** The type's square and its name: "Bug". */
export function TypeLabel({ type, className }: { type: IssueType; className?: string }) {
  const item = TYPES.find((t) => t.value === type) ?? TYPES[0];
  return (
    <span className={cn("inline-flex items-center gap-1", className)}>
      <TypeIcon type={type} decorative />
      {item.label}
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

export { initials };

/**
 * The older avatar, kept for pages not yet converted. New code uses UserAvatar from
 * "@/components/user-avatar" (the shadcn Avatar, with sizes).
 */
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
    <span className={cn("whitespace-nowrap", overdue && "font-medium text-destructive")}>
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
