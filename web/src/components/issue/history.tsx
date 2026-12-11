"use client";

import { useQuery } from "@tanstack/react-query";

import { ErrorState, ListSkeleton } from "@/components/page";
import { UserAvatar } from "@/components/user-avatar";
import { apiGet } from "@/lib/api";
import { formatDueDate, relativeTime, formatDateTime } from "@/lib/format";
import { PRIORITY_LABEL, TYPE_LABEL } from "@/lib/issues";
import type { HistoryEvent, IssueType } from "@/lib/types";

const FIELD_LABEL: Record<string, string> = {
  title: "the title",
  description: "the description",
  status: "the status",
  assignee: "the assignee",
  priority: "the priority",
  due_date: "the due date",
  labels: "the labels",
  type: "the type",
  parent: "the epic",
  sprint: "the sprint",
  story_points: "the story points",
  start_date: "the start date",
  estimate_hours: "the estimate (hours)",
  task_list: "the task list",
  parent_task: "the parent task",
  repeat: "the repeat",
  dependency: "a dependency",
  client: "the client",
  level: "the support level",
  satisfaction: "the satisfaction rating",
};

function show(field: string | null, value: unknown): string {
  if (value === null || value === undefined || (Array.isArray(value) && value.length === 0)) return "none";
  if (field === "priority") return PRIORITY_LABEL[value as number] ?? String(value);
  if (field === "type") return TYPE_LABEL[value as IssueType] ?? String(value);
  if (field === "due_date" || field === "start_date") return formatDueDate(value as string);
  if (field === "repeat") {
    const v = value as { unit?: string; interval?: number; repeats?: string };
    if (v.repeats) return `repeat of ${v.repeats}`;
    return `every ${v.interval === 1 ? "" : `${v.interval} `}${v.unit}${v.interval === 1 ? "" : "s"}`;
  }
  if (Array.isArray(value)) return value.join(", ");
  if (typeof value === "object") {
    const v = value as { name?: string; key?: string; title?: string };
    if (v.key) return `${v.key} ${v.title ?? ""}`.trim();
    return v.name ?? "";
  }
  return String(value);
}

export function describe(event: HistoryEvent): string {
  switch (event.kind) {
    case "created":
      return "created this";
    case "deleted":
      return "deleted this";
    case "restored":
      return "restored this";
    case "comment_added":
      return "commented";
    case "comment_edited":
      return "edited a comment";
    case "comment_deleted":
      return "deleted a comment";
    case "attachment_added":
      return `attached ${(event.new as { filename?: string } | null)?.filename ?? "a file"}`;
    case "attachment_removed":
      return `removed the file ${(event.old as { filename?: string } | null)?.filename ?? ""}`.trim();
    case "sprint_carried_over":
      return `carried this over to ${show("sprint", event.new)}`;
    case "field_changed": {
      const label = FIELD_LABEL[event.field ?? ""] ?? event.field ?? "a field";
      if (event.field === "description") return "updated the description";
      if (event.field === "title") return `renamed this from “${show("title", event.old)}” to “${show("title", event.new)}”`;
      if (event.field === "dependency") {
        return event.new ? `made this wait for ${show(null, event.new)}` : `removed the wait for ${show(null, event.old)}`;
      }
      return `changed ${label} from ${show(event.field, event.old)} to ${show(event.field, event.new)}`;
    }
    default:
      return event.kind.replaceAll("_", " ");
  }
}

/** `version` (the issue's updated_at) makes a change always load fresh history, even when an
 * earlier request was still in flight. */
export function History({ issueKey, version }: { issueKey: string; version?: string }) {
  const history = useQuery({
    queryKey: ["history", issueKey, version],
    queryFn: () => apiGet<HistoryEvent[]>(`/issues/${issueKey}/history`),
  });
  if (history.isPending) return <ListSkeleton rows={3} />;
  if (history.error) return <ErrorState error={history.error} onRetry={() => void history.refetch()} />;
  return (
    <ol className="flex flex-col gap-3">
      {[...history.data].reverse().map((event) => {
        const name = event.actor?.display_name ?? "Planwise";
        return (
          <li key={event.id} className="flex gap-2.5 text-sm">
            <UserAvatar name={name} className="mt-px" />
            <span className="min-w-0 break-words">
              <strong className="font-semibold">{name}</strong> {describe(event)}{" "}
              <time dateTime={event.created_at} title={formatDateTime(event.created_at)} className="text-xs whitespace-nowrap text-muted-foreground">
                {relativeTime(event.created_at)}
              </time>
            </span>
          </li>
        );
      })}
    </ol>
  );
}
