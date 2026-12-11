import type { ReactNode } from "react";

import { cn } from "@/lib/utils";

/**
 * The first line of a page that sits under a tab bar (the Admin pages, a project's pages).
 * Those pages have no PageHeader of their own, because the frame around them already shows
 * the title. This says in a sentence what the page is for and holds its actions on the
 * right, main action last. On a phone the actions move under the sentence.
 */
export function PageIntro({ children, actions, className }: { children?: ReactNode; actions?: ReactNode; className?: string }) {
  return (
    <div data-slot="page-intro" className={cn("flex flex-wrap items-center justify-between gap-x-4 gap-y-3", className)}>
      {children ? <p className="max-w-2xl min-w-0 text-sm text-muted-foreground">{children}</p> : null}
      {actions ? <div className="flex flex-wrap items-center gap-2 sm:ml-auto">{actions}</div> : null}
    </div>
  );
}
