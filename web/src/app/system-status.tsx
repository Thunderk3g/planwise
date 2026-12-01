"use client";

import { useQuery } from "@tanstack/react-query";

import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import { ApiError, apiGet } from "@/lib/api";

export function SystemStatus() {
  const { data, error, isPending } = useQuery({
    queryKey: ["health"],
    queryFn: () => apiGet<{ status: string }>("/health"),
    refetchInterval: 30_000,
  });

  let tone = "text-muted-foreground";
  let text = "Checking…";
  if (data?.status === "ok") {
    tone = "text-success";
    text = "Everything is working.";
  } else if (error) {
    tone = "text-danger";
    text =
      error instanceof ApiError
        ? error.message
        : "TaskHub is having trouble right now. Try again in a minute.";
  }

  return (
    <Card>
      <CardHeader>
        <CardTitle>System status</CardTitle>
      </CardHeader>
      <CardContent>
        <p role="status" aria-busy={isPending} data-testid="system-status" className={tone}>
          {text}
        </p>
      </CardContent>
    </Card>
  );
}
