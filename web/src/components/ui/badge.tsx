import * as React from "react";
import { cva, type VariantProps } from "class-variance-authority";

import { cn } from "@/lib/utils";

const badgeVariants = cva(
  "inline-flex items-center gap-1 rounded-full border px-2 py-0.5 text-xs font-medium whitespace-nowrap",
  {
    variants: {
      tone: {
        neutral: "border-border bg-muted text-foreground",
        todo: "border-transparent bg-slate-200 text-slate-800 dark:bg-slate-700 dark:text-slate-100",
        in_progress: "border-transparent bg-blue-100 text-blue-900 dark:bg-blue-900 dark:text-blue-100",
        done: "border-transparent bg-green-100 text-green-900 dark:bg-green-900 dark:text-green-100",
        warn: "border-transparent bg-amber-100 text-amber-900 dark:bg-amber-900 dark:text-amber-100",
        danger: "border-transparent bg-red-100 text-red-900 dark:bg-red-900 dark:text-red-100",
      },
    },
    defaultVariants: { tone: "neutral" },
  },
);

export interface BadgeProps
  extends React.HTMLAttributes<HTMLSpanElement>,
    VariantProps<typeof badgeVariants> {}

export function Badge({ className, tone, ...props }: BadgeProps) {
  return <span className={cn(badgeVariants({ tone }), className)} {...props} />;
}
