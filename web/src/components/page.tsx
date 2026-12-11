/**
 * The parts every page is made of (web/UI.md, "Page anatomy"):
 * PageHeader, PageIntro, Section, StatStrip, EmptyState, the loading skeletons and ErrorState.
 */
import Link from "next/link";
import { Fragment, useId, type ReactNode } from "react";

import { Alert, AlertActions } from "@/components/ui/alert";
import {
  Breadcrumb,
  BreadcrumbItem,
  BreadcrumbLink,
  BreadcrumbList,
  BreadcrumbPage,
  BreadcrumbSeparator,
} from "@/components/ui/breadcrumb";
import { Button } from "@/components/ui/button";
import { Empty, EmptyContent, EmptyDescription, EmptyHeader, EmptyMedia, EmptyTitle } from "@/components/ui/empty";
import { Skeleton } from "@/components/ui/skeleton";
import { Spinner } from "@/components/ui/spinner";
import { ApiError, errorText } from "@/lib/api";
import { cn } from "@/lib/utils";

export type Crumb = { label: ReactNode; href?: string };

/** "Projects / Marketing / MKT-4": links to the places above this one; the last is where you are. */
export function Breadcrumbs({ items, className }: { items: Crumb[]; className?: string }) {
  return (
    <Breadcrumb className={className}>
      <BreadcrumbList className="gap-1 sm:gap-1.5">
        {items.map((item, index) => (
          <Fragment key={index}>
            {index > 0 ? <BreadcrumbSeparator /> : null}
            <BreadcrumbItem className="min-w-0">
              {item.href ? (
                <BreadcrumbLink asChild className="truncate hover:underline">
                  <Link href={item.href}>{item.label}</Link>
                </BreadcrumbLink>
              ) : (
                <BreadcrumbPage className="truncate">{item.label}</BreadcrumbPage>
              )}
            </BreadcrumbItem>
          </Fragment>
        ))}
      </BreadcrumbList>
    </Breadcrumb>
  );
}

/**
 * The top of a page: where you are (optional breadcrumb), the page's one <h1>, a line that
 * says what the page is for, and its actions on the right. The main action goes last and is
 * the only filled button; anything else is `variant="outline"`.
 */
export function PageHeader({
  title,
  description,
  actions,
  breadcrumbs,
  className,
}: {
  title: ReactNode;
  description?: ReactNode;
  actions?: ReactNode;
  breadcrumbs?: Crumb[];
  className?: string;
}) {
  return (
    <div data-slot="page-header" className={cn("mb-4 flex flex-col gap-2 sm:mb-5", className)}>
      {breadcrumbs?.length ? <Breadcrumbs items={breadcrumbs} /> : null}
      <div className="flex flex-wrap items-start justify-between gap-x-4 gap-y-3">
        <div className="flex min-w-0 flex-col gap-1">
          <h1 className="text-[1.375rem] leading-tight font-bold tracking-tight sm:text-[1.625rem]">{title}</h1>
          {description ? <div className="text-sm text-muted-foreground sm:text-base">{description}</div> : null}
        </div>
        {actions ? <div className="flex flex-wrap items-center gap-2">{actions}</div> : null}
      </div>
    </div>
  );
}

/**
 * The first line of a page that sits under a tab bar (the Admin pages, a project's pages).
 * Those pages have no PageHeader of their own, because the frame around them already shows
 * the title. PageIntro says in a sentence what the page is for and holds its actions on the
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

/** A titled part of a page that is not a card: an <h2>, an optional note and actions, then content. */
export function Section({
  title,
  description,
  actions,
  children,
  className,
  id,
}: {
  title: ReactNode;
  description?: ReactNode;
  actions?: ReactNode;
  children: ReactNode;
  className?: string;
  /** Needed only when something links to the heading; one is made up otherwise. */
  id?: string;
}) {
  const madeUp = useId();
  const headingId = id ?? madeUp;
  return (
    <section data-slot="section" aria-labelledby={headingId} className={cn("flex flex-col gap-3", className)}>
      {/* The text takes the room that is left and wraps inside it, so the actions stay on the
          right however long the description is; they drop under it only when a description
          would be squeezed into a narrow column (a phone). A heading alone keeps them beside it. */}
      <div className="flex flex-wrap items-start justify-between gap-x-4 gap-y-2">
        <div className={cn("flex flex-1 flex-col gap-0.5", description ? "min-w-[min(100%,18rem)]" : "min-w-0")}>
          <h2 id={headingId} className="flex flex-wrap items-center gap-x-3 gap-y-1 text-lg leading-tight font-semibold">
            {title}
          </h2>
          {description ? <p className="text-sm text-muted-foreground">{description}</p> : null}
        </div>
        {actions ? <div className="flex shrink-0 flex-wrap items-center gap-2 sm:ml-auto sm:justify-end">{actions}</div> : null}
      </div>
      {children}
    </section>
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
            <div className={cn("text-xl leading-tight font-bold tabular-nums sm:text-2xl print:text-lg", stat.danger && "text-destructive")}>{stat.value}</div>
            <div className="mt-0.5 text-sm text-muted-foreground">{stat.label}</div>
            {stat.detail ? <div className="mt-0.5 text-xs text-muted-foreground">{stat.detail}</div> : null}
          </>
        );
        return (
          <li key={stat.label} className="min-w-0 bg-card last:odd:col-span-2 sm:last:odd:col-span-1">
            {stat.href ? (
              <Link href={stat.href} className="block h-full px-3 py-3 outline-none hover:bg-accent focus-visible:bg-accent focus-visible:ring-[3px] focus-visible:ring-ring/50 focus-visible:ring-inset sm:px-4">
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

/**
 * What a list shows when it has nothing: say what would be here, and what to do next.
 * `action` is the button that fixes it ("New project"); leave it out for people who cannot.
 * `compact` is for an empty list inside a card or panel.
 *
 * The title is a heading. `headingLevel` puts it in the page's outline: `h2` (the default)
 * straight under the page title, `h3` inside a Section or a card that has its own `h2`, `h4`
 * one level further in, and `h1` only when the empty state is the whole page (not found).
 */
export function EmptyState({
  title,
  children,
  action,
  icon,
  compact = false,
  headingLevel = "h2",
  className,
}: {
  title: string;
  children?: ReactNode;
  action?: ReactNode;
  /** A lucide icon element, for example <FolderIcon />. */
  icon?: ReactNode;
  compact?: boolean;
  headingLevel?: "h1" | "h2" | "h3" | "h4";
  className?: string;
}) {
  return (
    <Empty className={cn("border bg-card", compact ? "gap-3 p-4 md:p-6" : "", className)}>
      <EmptyHeader>
        {icon ? <EmptyMedia variant="icon">{icon}</EmptyMedia> : null}
        <EmptyTitle as={headingLevel} className={cn(compact && "text-base")}>
          {title}
        </EmptyTitle>
        {children ? <EmptyDescription>{children}</EmptyDescription> : null}
      </EmptyHeader>
      {action ? <EmptyContent>{action}</EmptyContent> : null}
    </Empty>
  );
}

/** A spinner and a word, for a small wait inside something (a menu, a panel). Pages use a skeleton. */
export function Loading({ label = "Loading…", className }: { label?: string; className?: string }) {
  return (
    <p role="status" className={cn("flex items-center justify-center gap-2 py-8 text-sm text-muted-foreground", className)}>
      <Spinner aria-hidden="true" role={undefined} aria-label={undefined} />
      {label}
    </p>
  );
}

/** Wraps skeleton shapes so a screen reader hears "Loading" once instead of nothing. */
function SkeletonGroup({ label = "Loading", className, children }: { label?: string; className?: string; children: ReactNode }) {
  return (
    <div role="status" aria-busy="true" className={className}>
      <span className="sr-only">{label}</span>
      {children}
    </div>
  );
}

/** Rows of a list while it loads. Give it about as many rows as usually arrive. */
export function ListSkeleton({ rows = 4, className }: { rows?: number; className?: string }) {
  return (
    <SkeletonGroup className={cn("flex flex-col divide-y rounded-lg border bg-card", className)}>
      {Array.from({ length: rows }, (_, i) => (
        <div key={i} className="flex items-center gap-3 px-3 py-3">
          <Skeleton className="size-6 shrink-0 rounded-full" />
          <Skeleton className={cn("h-4", i % 3 === 0 ? "w-1/2" : i % 3 === 1 ? "w-2/3" : "w-2/5")} />
          <Skeleton className="ml-auto h-4 w-16" />
        </div>
      ))}
    </SkeletonGroup>
  );
}

/** A table while it loads: a header line and `rows` lines of `columns` cells. */
export function TableSkeleton({ rows = 5, columns = 4, className }: { rows?: number; columns?: number; className?: string }) {
  return (
    <SkeletonGroup className={cn("overflow-hidden rounded-lg border bg-card", className)}>
      <div className="flex gap-4 border-b bg-muted/50 px-3 py-3">
        {Array.from({ length: columns }, (_, c) => (
          <Skeleton key={c} className={cn("h-3.5", c === 0 ? "w-1/3" : "w-20", c > 1 && "hidden sm:block")} />
        ))}
      </div>
      {Array.from({ length: rows }, (_, r) => (
        <div key={r} className="flex gap-4 border-b px-3 py-3 last:border-b-0">
          {Array.from({ length: columns }, (_, c) => (
            <Skeleton key={c} className={cn("h-4", c === 0 ? "w-1/3" : "w-20", c > 1 && "hidden sm:block")} />
          ))}
        </div>
      ))}
    </SkeletonGroup>
  );
}

/** One card while it loads: a title line and a few lines of text. */
export function CardSkeleton({ lines = 3, className }: { lines?: number; className?: string }) {
  return (
    <SkeletonGroup className={cn("flex flex-col gap-3 rounded-lg border bg-card p-4 sm:p-5", className)}>
      <Skeleton className="h-5 w-2/5" />
      {Array.from({ length: lines }, (_, i) => (
        <Skeleton key={i} className={cn("h-4", i === lines - 1 ? "w-3/5" : "w-full")} />
      ))}
    </SkeletonGroup>
  );
}

/** A grid of cards while it loads (the Projects page). */
export function CardGridSkeleton({ cards = 6, className }: { cards?: number; className?: string }) {
  return (
    <SkeletonGroup className={cn("grid gap-3 sm:grid-cols-2 sm:gap-4 xl:grid-cols-3", className)}>
      {Array.from({ length: cards }, (_, i) => (
        <div key={i} className="flex flex-col gap-3 rounded-lg border bg-card p-4">
          <Skeleton className="h-4 w-16" />
          <Skeleton className="h-5 w-3/5" />
          <Skeleton className="h-4 w-full" />
          <Skeleton className="h-4 w-2/5" />
        </div>
      ))}
    </SkeletonGroup>
  );
}

/**
 * A whole page while its first request runs: the header, an optional row of figures, then
 * `children` (more skeletons) or two cards. It takes about the room the real page will, so
 * nothing jumps when the data arrives.
 */
export function PageSkeleton({ stats = false, children, className }: { stats?: boolean; children?: ReactNode; className?: string }) {
  return (
    <SkeletonGroup label="Loading the page" className={cn("flex flex-col gap-4", className)}>
      <div className="mb-1 flex flex-col gap-2">
        <Skeleton className="h-8 w-56 max-w-full" />
        <Skeleton className="h-4 w-80 max-w-full" />
      </div>
      {stats ? <Skeleton className="h-[4.75rem] w-full rounded-lg" /> : null}
      {children ?? (
        <div className="grid gap-4 lg:grid-cols-2">
          <div className="flex flex-col gap-3 rounded-lg border bg-card p-4 sm:p-5">
            <Skeleton className="h-5 w-2/5" />
            <Skeleton className="h-4 w-full" />
            <Skeleton className="h-4 w-full" />
            <Skeleton className="h-4 w-3/5" />
          </div>
          <div className="flex flex-col gap-3 rounded-lg border bg-card p-4 sm:p-5">
            <Skeleton className="h-5 w-2/5" />
            <Skeleton className="h-4 w-full" />
            <Skeleton className="h-4 w-3/5" />
          </div>
        </div>
      )}
    </SkeletonGroup>
  );
}

/**
 * A failed request. Not-found and no-access read the same (architecture.md 8). Pass the
 * query's `refetch` as `onRetry` so the person can try again without reloading the page.
 */
export function ErrorState({
  error,
  what,
  onRetry,
  back,
  className,
}: {
  error: unknown;
  what?: string;
  onRetry?: () => void;
  /** Where to go when the thing is not there: a whole page that failed (a project, an item) offers a way out. */
  back?: { href: string; label: string };
  className?: string;
}) {
  const way = back ? (
    <Button size="sm" variant="outline" asChild>
      <Link href={back.href}>{back.label}</Link>
    </Button>
  ) : null;
  if (error instanceof ApiError && error.status === 404 && what) {
    return (
      <Alert variant="destructive" className={className}>
        We can&apos;t show {what}. It may not exist, or you may not be a member of this project. Ask
        the person who shared the link, or a Planwise admin, to add you.
        {way ? <AlertActions>{way}</AlertActions> : null}
      </Alert>
    );
  }
  return (
    <Alert variant="destructive" className={className}>
      {errorText(error)}
      {onRetry || way ? (
        <AlertActions>
          {onRetry ? (
            <Button size="sm" variant="outline" onClick={onRetry}>
              Try again
            </Button>
          ) : null}
          {way}
        </AlertActions>
      ) : null}
    </Alert>
  );
}
