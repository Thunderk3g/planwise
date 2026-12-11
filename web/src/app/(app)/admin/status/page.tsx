"use client";

import { useMutation, useQuery } from "@tanstack/react-query";

import { ErrorState, Loading } from "@/components/page";
import { useMe } from "@/components/session";
import { Alert } from "@/components/ui/alert";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Card, CardContent } from "@/components/ui/card";
import { apiGet, apiPost, errorText } from "@/lib/api";
import type { StatusCheck } from "@/lib/types";

const LEVEL = {
  ok: { label: "OK", tone: "done" as const },
  warn: { label: "Needs attention", tone: "warning" as const },
  critical: { label: "Action needed", tone: "destructive" as const },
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

  if (status.isPending) return <Loading />;
  if (status.error) return <ErrorState error={status.error} />;

  return (
    <div className="flex flex-col gap-3">
      <p className="text-sm text-muted-foreground">Planwise version {status.data.version}. Checks refresh every minute.</p>
      {status.data.checks.map((check) => (
        <Card key={check.key}>
          <CardContent className="flex flex-col gap-2">
            <div className="flex flex-wrap items-center justify-between gap-2">
              <h2 className="font-semibold">{check.title}</h2>
              <Badge variant={LEVEL[check.level].tone}>{LEVEL[check.level].label}</Badge>
            </div>
            <p className="text-sm">{check.summary}</p>
            {check.level !== "ok" ? <p className="text-sm text-muted-foreground">What to do: {check.fix}</p> : null}
            {check.key === "email" && me.smtp_configured ? (
              <div className="flex flex-col items-start gap-2">
                <Button size="sm" variant="outline" disabled={testEmail.isPending} onClick={() => testEmail.mutate()}>
                  Send a test email to me
                </Button>
                {testEmail.data ? (
                  <Alert variant={testEmail.data.sent ? "success" : "destructive"}>
                    {testEmail.data.sent ? `Sent to ${testEmail.data.to}.` : `Not sent: ${testEmail.data.error}`}
                  </Alert>
                ) : null}
                {testEmail.error ? <Alert variant="destructive">{errorText(testEmail.error)}</Alert> : null}
              </div>
            ) : null}
          </CardContent>
        </Card>
      ))}
    </div>
  );
}
