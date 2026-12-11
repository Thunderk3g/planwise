"use client";

import { useMutation, useQuery } from "@tanstack/react-query";
import { CircleAlertIcon, CircleCheckIcon, SendIcon, TriangleAlertIcon } from "lucide-react";

import { ErrorState, ListSkeleton } from "@/components/page";
import { PageIntro } from "@/components/page-intro";
import { useMe } from "@/components/session";
import { Alert } from "@/components/ui/alert";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { apiGet, apiPost, errorText } from "@/lib/api";
import type { StatusCheck } from "@/lib/types";

const LEVEL = {
  ok: { label: "OK", tone: "done" as const, Icon: CircleCheckIcon, colour: "text-success" },
  warn: { label: "Needs attention", tone: "warning" as const, Icon: TriangleAlertIcon, colour: "text-warning" },
  critical: { label: "Action needed", tone: "destructive" as const, Icon: CircleAlertIcon, colour: "text-destructive" },
};

export default function StatusPage() {
  const me = useMe();
  const status = useQuery({
    queryKey: ["admin", "status"],
    queryFn: () => apiGet<{ level: string; checks: StatusCheck[]; version: string }>("/admin/status"),
    refetchInterval: 60_000,
  });
  const testEmail = useMutation({
    mutationFn: () => apiPost<{ sent: boolean; to?: string; error?: string }>("/admin/status/test-email"),
  });

  if (status.isPending) return <ListSkeleton rows={6} />;
  if (status.error && !status.data) return <ErrorState error={status.error} onRetry={() => void status.refetch()} />;

  const critical = status.data.checks.filter((check) => check.level === "critical").length;
  const warn = status.data.checks.filter((check) => check.level === "warn").length;

  return (
    <div className="flex min-w-0 flex-col gap-4">
      <PageIntro>Planwise version {status.data.version}. Checks refresh every minute.</PageIntro>
      {critical ? (
        <Alert variant="destructive">
          {critical === 1 ? "1 check needs action now." : `${critical} checks need action now.`} Each one says what to do.
        </Alert>
      ) : warn ? (
        <Alert variant="warning">
          {warn === 1 ? "1 check needs attention." : `${warn} checks need attention.`} Each one says what to do.
        </Alert>
      ) : (
        <Alert variant="success">Everything is working as it should.</Alert>
      )}
      <ul className="flex flex-col divide-y rounded-lg border bg-card">
        {status.data.checks.map((check) => {
          const level = LEVEL[check.level];
          return (
            <li key={check.key} className="flex gap-3 px-3 py-3 sm:px-4">
              <level.Icon aria-hidden className={`mt-0.5 size-5 shrink-0 ${level.colour}`} />
              <div className="flex min-w-0 flex-1 flex-col gap-1.5">
                <div className="flex flex-wrap items-center justify-between gap-2">
                  <h2 className="text-base leading-tight font-semibold">{check.title}</h2>
                  <Badge variant={level.tone}>{level.label}</Badge>
                </div>
                <p className="text-sm break-words">{check.summary}</p>
                {check.level !== "ok" ? (
                  <p className="text-sm break-words text-muted-foreground">
                    <span className="font-medium text-foreground">What to do:</span> {check.fix}
                  </p>
                ) : null}
                {check.key === "email" && me.smtp_configured ? (
                  <div className="mt-1 flex flex-col items-start gap-2">
                    <Button size="sm" variant="outline" disabled={testEmail.isPending} onClick={() => testEmail.mutate()}>
                      <SendIcon aria-hidden />
                      {testEmail.isPending ? "Sending…" : "Send a test email to me"}
                    </Button>
                    {testEmail.data ? (
                      <Alert variant={testEmail.data.sent ? "success" : "destructive"}>
                        {testEmail.data.sent ? `Sent to ${testEmail.data.to}.` : `Not sent: ${testEmail.data.error}`}
                      </Alert>
                    ) : null}
                    {testEmail.error ? <Alert variant="destructive">{errorText(testEmail.error)}</Alert> : null}
                  </div>
                ) : null}
              </div>
            </li>
          );
        })}
      </ul>
    </div>
  );
}
