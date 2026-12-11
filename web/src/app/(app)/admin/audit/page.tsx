"use client";

import { useQuery } from "@tanstack/react-query";
import { ShieldCheckIcon } from "lucide-react";

import { EmptyState, ErrorState, ListSkeleton } from "@/components/page";
import { PageIntro } from "@/components/page-intro";
import { apiGet } from "@/lib/api";
import { formatDateTime } from "@/lib/format";

type AuditEntry = {
  id: string;
  created_at: string;
  actor: string | null;
  action: string;
  target_type: string | null;
  details: Record<string, unknown>;
};

export default function AuditPage() {
  const audit = useQuery({ queryKey: ["admin", "audit"], queryFn: () => apiGet<AuditEntry[]>("/admin/audit") });
  if (audit.isPending) return <ListSkeleton rows={8} />;
  if (audit.error) return <ErrorState error={audit.error} onRetry={() => void audit.refetch()} />;
  if (!audit.data.length) {
    return (
      <EmptyState icon={<ShieldCheckIcon />} title="Nothing recorded yet">
        Invites, role changes, deactivations, password resets and exports are listed here as they happen.
      </EmptyState>
    );
  }
  return (
    <div className="flex min-w-0 flex-col gap-4">
      <PageIntro>
        The latest 200 security-relevant actions: invites, role changes, deactivations, resets and exports. Newest first.
      </PageIntro>
      <ul className="flex flex-col divide-y rounded-lg border bg-card text-sm">
        {audit.data.map((entry) => {
          const details = Object.entries(entry.details)
            .filter(([, v]) => v !== null && v !== undefined && v !== "")
            .map(([k, v]) => `${k}: ${Array.isArray(v) ? v.join(", ") : String(v)}`)
            .join("; ");
          return (
            <li key={entry.id} className="flex flex-col gap-x-4 gap-y-0.5 px-3 py-2.5 sm:flex-row sm:items-baseline sm:justify-between sm:px-4">
              <span className="min-w-0 break-words">
                <strong className="font-semibold">{entry.actor ?? "Unknown"}</strong> {entry.action.replaceAll(".", " ").replaceAll("_", " ")}
                {details ? <span className="block text-muted-foreground">{details}</span> : null}
              </span>
              <span className="text-xs whitespace-nowrap text-muted-foreground tabular-nums sm:text-sm">{formatDateTime(entry.created_at)}</span>
            </li>
          );
        })}
      </ul>
    </div>
  );
}
