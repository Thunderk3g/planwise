"use client";

import { useQuery } from "@tanstack/react-query";

import { EmptyState, ErrorState, Loading } from "@/components/page";
import { Card, CardContent } from "@/components/ui/card";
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
  if (audit.isPending) return <Loading />;
  if (audit.error) return <ErrorState error={audit.error} />;
  if (!audit.data.length) return <EmptyState title="Nothing recorded yet" />;
  return (
    <Card>
      <CardContent className="pt-6">
        <p className="mb-3 text-sm text-muted-foreground">
          The latest 200 security-relevant actions: invites, role changes, deactivations, resets and exports.
        </p>
        <ul className="flex flex-col divide-y text-sm">
          {audit.data.map((entry) => (
            <li key={entry.id} className="flex flex-wrap justify-between gap-2 py-2">
              <span>
                <strong>{entry.actor ?? "Unknown"}</strong> {entry.action.replaceAll(".", " ").replaceAll("_", " ")}
                {Object.keys(entry.details).length ? (
                  <span className="text-muted-foreground">
                    {" "}
                    ({Object.entries(entry.details)
                      .filter(([, v]) => v !== null && v !== undefined && v !== "")
                      .map(([k, v]) => `${k}: ${Array.isArray(v) ? v.join(", ") : String(v)}`)
                      .join("; ")}
                    )
                  </span>
                ) : null}
              </span>
              <span className="text-muted-foreground">{formatDateTime(entry.created_at)}</span>
            </li>
          ))}
        </ul>
      </CardContent>
    </Card>
  );
}
