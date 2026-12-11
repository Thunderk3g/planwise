"use client";

/** Shared pieces for the planning screens: the project outline, progress bars and hours. */
import { useQuery } from "@tanstack/react-query";

import { apiGet } from "@/lib/api";
import { formatDueDate } from "@/lib/format";
import type { CustomField, Outline } from "@/lib/types";
import { cn } from "@/lib/utils";

export function outlineKey(key: string) {
  return ["project", key, "outline"] as const;
}

export function useOutline(key: string, enabled = true) {
  return useQuery({
    queryKey: outlineKey(key),
    queryFn: () => apiGet<Outline>(`/projects/${key}/outline`),
    enabled,
  });
}

export function useFields(key: string, enabled = true) {
  return useQuery({
    queryKey: ["project", key, "fields"],
    queryFn: () => apiGet<CustomField[]>(`/projects/${key}/fields`),
    enabled,
    staleTime: 60_000,
  });
}

/** 12.5 -> "12.5 h", 8 -> "8 h" */
export function hours(value: number | null | undefined): string {
  if (value === null || value === undefined) return "–";
  return `${Math.round(value * 100) / 100} h`;
}

export function dateRange(start: string | null, end: string | null): string {
  if (!start && !end) return "No dates";
  if (start && end) return `${formatDueDate(start, false)} – ${formatDueDate(end)}`;
  return start ? `From ${formatDueDate(start)}` : `Until ${formatDueDate(end)}`;
}

export function Progress({
  percent,
  className,
  label = true,
}: {
  percent: number;
  className?: string;
  label?: boolean;
}) {
  // Spans, not the block-level Progress from ui/progress: this one sits inside table cells,
  // headings and lines of text. Use ui/progress for a bar on its own line (an upload).
  const value = Math.min(100, Math.max(0, percent));
  return (
    <span data-slot="percent-complete" className={cn("inline-flex items-center gap-2", className)}>
      <span className="h-1.5 w-24 overflow-hidden rounded-full bg-primary/15" role="img" aria-label={`${percent}% complete`}>
        <span className={cn("block h-1.5 rounded-full transition-[width]", percent >= 100 ? "bg-success" : "bg-primary")} style={{ width: `${value}%` }} />
      </span>
      {label ? <span className="w-9 text-right text-xs tabular-nums text-muted-foreground">{percent}%</span> : null}
    </span>
  );
}
