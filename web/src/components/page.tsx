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
    <div className={cn("mb-6 flex flex-wrap items-start justify-between gap-4", className)}>
      <div className="flex min-w-0 flex-col gap-1">
        <h1 className="text-2xl font-bold tracking-tight">{title}</h1>
        {description ? <div className="text-muted-foreground">{description}</div> : null}
      </div>
      {actions ? <div className="flex flex-wrap items-center gap-2">{actions}</div> : null}
    </div>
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
    <div className="flex flex-col items-center gap-3 rounded-lg border border-dashed px-6 py-12 text-center">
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
      <Alert tone="danger">
        We can&apos;t show {what}. It may not exist, or you may not be a member of this project. Ask
        the person who shared the link, or a Planwise admin, to add you.
      </Alert>
    );
  }
  return <Alert tone="danger">{errorText(error)}</Alert>;
}
