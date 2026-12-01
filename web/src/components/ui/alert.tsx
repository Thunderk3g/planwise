import * as React from "react";

import { cn } from "@/lib/utils";

const tones = {
  info: "border-border bg-muted",
  success: "border-success/40 bg-success/10",
  warn: "border-amber-400/60 bg-amber-50 dark:bg-amber-950",
  danger: "border-danger/50 bg-danger/10",
};

export function Alert({
  tone = "info",
  className,
  ...props
}: React.HTMLAttributes<HTMLDivElement> & { tone?: keyof typeof tones }) {
  return (
    <div
      role={tone === "danger" ? "alert" : "status"}
      className={cn("rounded-md border px-4 py-3 text-sm", tones[tone], className)}
      {...props}
    />
  );
}
