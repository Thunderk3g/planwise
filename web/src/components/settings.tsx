/**
 * Settings pages (web/UI.md, "Settings"): a column of sections, one subject each. A section
 * is a card with a heading, a line that says what the setting does in plain words, the
 * controls, and (for a form) its own Save button in the footer. A control that saves at once
 * (a switch, a select) needs no button; confirm it with a toast instead.
 */
import type { ReactNode } from "react";

import { Card, CardAction, CardContent, CardDescription, CardFooter, CardHeader, CardTitle } from "@/components/ui/card";
import { cn } from "@/lib/utils";

/** The column of sections. `columns` puts short, unrelated sections side by side on wide screens. */
export function SettingsLayout({ children, columns = 1, className }: { children: ReactNode; columns?: 1 | 2; className?: string }) {
  return (
    <div data-slot="settings-layout" className={cn("grid items-start gap-4", columns === 2 ? "lg:grid-cols-2" : "max-w-3xl", className)}>
      {children}
    </div>
  );
}

export function SettingsSection({
  title,
  description,
  action,
  children,
  footer,
  onSubmit,
  danger = false,
  className,
}: {
  title: string;
  /** What this setting changes and for whom, in a sentence or two. */
  description?: ReactNode;
  /** A button in the top right corner ("Add member"). */
  action?: ReactNode;
  children: ReactNode;
  /** The buttons of a form section, main action first: <Button type="submit">Save</Button>. */
  footer?: ReactNode;
  /** Makes the section a form: the children and the footer are submitted together. */
  onSubmit?: () => void;
  /** For things that cannot be undone (archive, delete): a red edge and heading. */
  danger?: boolean;
  className?: string;
}) {
  const body = (
    <>
      <CardContent className="flex flex-col gap-4">{children}</CardContent>
      {footer ? <CardFooter className="flex-wrap gap-2">{footer}</CardFooter> : null}
    </>
  );
  return (
    <Card data-slot="settings-section" className={cn(danger && "border-destructive/50", className)}>
      {/* The action keeps its place in the top right corner; a long description wraps beside it. */}
      <CardHeader className="gap-x-4 has-data-[slot=card-action]:grid-cols-[minmax(0,1fr)_auto]">
        <CardTitle className={cn(danger && "text-destructive")}>{title}</CardTitle>
        {description ? <CardDescription>{description}</CardDescription> : null}
        {action ? <CardAction>{action}</CardAction> : null}
      </CardHeader>
      {onSubmit ? (
        <form
          className="contents"
          onSubmit={(event) => {
            event.preventDefault();
            onSubmit();
          }}
        >
          {body}
        </form>
      ) : (
        body
      )}
    </Card>
  );
}
