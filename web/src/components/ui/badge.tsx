import * as React from "react";
import { cva, type VariantProps } from "class-variance-authority";

import { cn } from "@/lib/utils";

// Lozenges: small, bold, uppercase, one colour per meaning.
const badgeVariants = cva(
  "inline-flex items-center gap-1 rounded-[3px] px-1.5 py-px text-[11px] font-bold uppercase leading-4 tracking-[0.02em] whitespace-nowrap",
  {
    variants: {
      tone: {
        neutral: "bg-[#dcdfe4] text-[#44546f] dark:bg-[#454f59] dark:text-[#c7d1db]",
        todo: "bg-[#dcdfe4] text-[#44546f] dark:bg-[#454f59] dark:text-[#c7d1db]",
        in_progress: "bg-[#cce0ff] text-[#0055cc] dark:bg-[#09326c] dark:text-[#85b8ff]",
        done: "bg-[#baf3db] text-[#216e4e] dark:bg-[#164b35] dark:text-[#7ee2b8]",
        warn: "bg-[#f8e6a0] text-[#7f5f01] dark:bg-[#533f04] dark:text-[#f5cd47]",
        danger: "bg-[#ffd5d2] text-[#ae2e24] dark:bg-[#5d1f1a] dark:text-[#fd9891]",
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
