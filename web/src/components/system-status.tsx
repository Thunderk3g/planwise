"use client";

import { useQuery } from "@tanstack/react-query";

import { ApiError, apiGet } from "@/lib/api";
import { cn } from "@/lib/utils";

/** One line under the sign-in form: is the server answering? A dot and words, never colour alone. */
export function SystemStatus() {
  const { data, error, isPending } = useQuery({
    queryKey: ["health"],
    queryFn: () => apiGet<{ status: string }>("/health"),
    refetchInterval: 30_000,
  });

  let tone = "text-muted-foreground";
  let dot = "bg-muted-foreground";
  let text = "Checking…";
  if (data?.status === "ok") {
    tone = "text-success";
    dot = "bg-success";
    text = "Everything is working.";
  } else if (error) {
    tone = "text-destructive";
    dot = "bg-destructive";
    text =
      error instanceof ApiError
        ? error.message
        : "Planwise is having trouble right now. Try again in a minute.";
  }

  return (
    <p className="flex flex-wrap items-center justify-center gap-x-1.5 text-center text-sm">
      <span aria-hidden className={cn("size-2 rounded-full", dot)} />
      <span className="text-muted-foreground">System status:</span>
      <span role="status" aria-busy={isPending} data-testid="system-status" className={tone}>
        {text}
      </span>
    </p>
  );
}
