"use client";

import { useQuery } from "@tanstack/react-query";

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
        : "Planwise is having trouble right now. Try again in a minute.";
  }

  return (
    <p className="text-center text-sm">
      <span className="text-muted-foreground">System status: </span>
      <span role="status" aria-busy={isPending} data-testid="system-status" className={tone}>
        {text}
      </span>
    </p>
  );
}
