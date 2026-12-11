import Link from "next/link";
import type { ReactNode } from "react";

import { Alert } from "@/components/ui/alert";
import { ApiError, errorText } from "@/lib/api";
import { cn } from "@/lib/utils";

export function PageHeader({
  title,
  description,
  actions,
  className,
}: {
  title: ReactNode;
  description?: ReactNode;
  actions?: ReactNode;
  className?: string;
}) {
  return (
    <div className={cn("mb-4 flex flex-wrap items-start justify-between gap-x-4 gap-y-3 sm:mb-5", className)}>
      <div className="flex min-w-0 flex-col gap-1">
        <h1 className="text-[1.375rem] leading-tight font-bold tracking-tight sm:text-[1.625rem]">{title}</h1>
        {description ? <div className="text-sm text-muted-foreground sm:text-base">{description}</div> : null}
      </div>
      {actions ? <div className="flex flex-wrap items-center gap-2">{actions}</div> : null}
    </div>
  );
}

export type Stat = { label: string; value: ReactNode; detail?: ReactNode; href?: string; danger?: boolean };

/** A row of figures in one frame: the number, what it counts, and an optional note. */
export function StatStrip({ stats, className }: { stats: Stat[]; className?: string }) {
  return (
    <ul
      className={cn(
        "grid grid-cols-2 gap-px overflow-hidden rounded-lg border bg-border sm:grid-flow-col sm:auto-cols-fr sm:grid-cols-none print:grid-flow-col print:auto-cols-fr print:grid-cols-none",
        className,
      )}
    >
      {stats.map((stat) => {
        const body = (
          <>
            <div className={cn("text-xl font-bold tabular-nums leading-tight sm:text-2xl print:text-lg", stat.danger && "text-danger")}>{stat.value}</div>
            <div className="mt-0.5 text-sm text-muted-foreground">{stat.label}</div>
            {stat.detail ? <div className="mt-0.5 text-xs text-muted-foreground">{stat.detail}</div> : null}
          </>
        );
        return (
          <li key={stat.label} className="min-w-0 bg-card last:odd:col-span-2 sm:last:odd:col-span-1">
            {stat.href ? (
              <Link href={stat.href} className="block h-full px-3 py-3 hover:bg-accent sm:px-4 focus-visible:bg-accent focus-visible:outline-none">
                {body}
              </Link>
            ) : (
              <div className="h-full px-3 py-3 sm:px-4 print:px-2 print:py-2">{body}</div>
            )}
          </li>
        );
      })}
    </ul>
  );
}

export function EmptyState({
  title,
  children,
  action,
}: {
  title: string;
  children?: ReactNode;
  action?: ReactNode;
}) {
  return (
    <div className="flex flex-col items-center gap-3 rounded-lg border border-dashed bg-card px-4 py-8 text-center sm:px-6 sm:py-10">
      <h2 className="text-lg font-semibold">{title}</h2>
      {children ? <div className="max-w-md text-muted-foreground">{children}</div> : null}
      {action}
    </div>
  );
}

export function Loading({ label = "Loading…" }: { label?: string }) {
  return (
    <p role="status" className="py-8 text-center text-muted-foreground">
      {label}
    </p>
  );
}

/** Query errors. Not-found and no-access read the same (architecture.md 8). */
export function ErrorState({ error, what }: { error: unknown; what?: string }) {
  if (error instanceof ApiError && error.status === 404 && what) {
    return (
      <Alert variant="destructive">
        We can&apos;t show {what}. It may not exist, or you may not be a member of this project. Ask
        the person who shared the link, or a Planwise admin, to add you.
      </Alert>
    );
  }
  return <Alert variant="destructive">{errorText(error)}</Alert>;
}
