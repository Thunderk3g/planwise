import * as React from "react"
import { cva, type VariantProps } from "class-variance-authority"
import { cn } from "@/lib/utils"
import { Slot } from "radix-ui"

// Planwise: the status variants are lozenges (small, bold, uppercase), one colour per meaning
// everywhere: grey = not started, blue = in progress, green = done, amber = needs attention,
// red = problem. `outline` and `secondary` are plain labels for facts that are not a status
// (a role, a count, a group). The colour is never the only cue: a badge always has words.
const lozenge = "rounded-[3px] px-1.5 py-px text-[11px] leading-4 font-bold tracking-[0.02em] uppercase"

const badgeVariants = cva(
  "inline-flex w-fit shrink-0 items-center justify-center gap-1 overflow-hidden rounded-md border border-transparent px-2 py-0.5 text-xs font-medium whitespace-nowrap transition-[color,box-shadow] focus-visible:border-ring focus-visible:ring-[3px] focus-visible:ring-ring/50 aria-invalid:border-destructive aria-invalid:ring-destructive/20 dark:aria-invalid:ring-destructive/40 [&>svg]:pointer-events-none [&>svg]:size-3",
  {
    variants: {
      variant: {
        default: "bg-primary text-primary-foreground [a&]:hover:bg-primary/90",
        secondary:
          "bg-secondary text-secondary-foreground [a&]:hover:bg-secondary/90",
        outline:
          "border-border text-foreground [a&]:hover:bg-accent [a&]:hover:text-accent-foreground",
        neutral: `${lozenge} bg-[#dcdfe4] text-[#44546f] dark:bg-[#454f59] dark:text-[#c7d1db]`,
        todo: `${lozenge} bg-[#dcdfe4] text-[#44546f] dark:bg-[#454f59] dark:text-[#c7d1db]`,
        in_progress: `${lozenge} bg-[#cce0ff] text-[#0055cc] dark:bg-[#09326c] dark:text-[#85b8ff]`,
        done: `${lozenge} bg-[#baf3db] text-[#216e4e] dark:bg-[#164b35] dark:text-[#7ee2b8]`,
        warning: `${lozenge} bg-[#f8e6a0] text-[#7f5f01] dark:bg-[#533f04] dark:text-[#f5cd47]`,
        destructive: `${lozenge} bg-[#ffd5d2] text-[#ae2e24] dark:bg-[#5d1f1a] dark:text-[#fd9891]`,
      },
    },
    defaultVariants: {
      variant: "neutral",
    },
  }
)

type BadgeVariant = NonNullable<VariantProps<typeof badgeVariants>["variant"]>

function Badge({
  className,
  variant = "neutral",
  asChild = false,
  ...props
}: React.ComponentProps<"span"> &
  VariantProps<typeof badgeVariants> & { asChild?: boolean }) {
  const Comp = asChild ? Slot.Root : "span"

  return (
    <Comp
      data-slot="badge"
      data-variant={variant}
      className={cn(badgeVariants({ variant }), className)}
      {...props}
    />
  )
}

export { Badge, badgeVariants, type BadgeVariant }
