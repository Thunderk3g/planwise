"use client";

/**
 * What a route's error boundary and the not-found page show. Both are drawn inside the shell
 * (the menu and the session stay), from the same blocks as any other page: a PageHeader, an
 * Alert with its actions, an EmptyState. Text typed before a failure is safe: drafts live in
 * the browser's storage, not in the screen that broke.
 */
import { useQueryClient } from "@tanstack/react-query";
import { CompassIcon } from "lucide-react";
import Link from "next/link";
import { useEffect, type ReactNode } from "react";

import { AppShell } from "@/components/app-shell";
import { CreateButton } from "@/components/issue/create-dialog";
import { EmptyState, PageHeader } from "@/components/page";
import { useMe } from "@/components/session";
import { PortalShell } from "@/components/tickets/portal-shell";
import { Alert, AlertActions } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";

/** `home` is where "Go to …" leads: the app's Home, or the help portal for its pages. */
export function RouteError({ error, retry, portal = false }: { error: unknown; retry: () => void; portal?: boolean }) {
  const queryClient = useQueryClient();
  useEffect(() => {
    console.error(error);
  }, [error]);
  const again = () => {
    // An answer the page was drawn from may be what broke it: fetch everything again
    // (all but the session), or the same answer would break the page a second time.
    void queryClient.resetQueries({ predicate: (query) => query.queryKey[0] !== "me" });
    retry();
  };
  return (
    <div className="flex max-w-3xl flex-col">
      <PageHeader title="This page could not be shown" />
      <Alert variant="destructive">
        Something went wrong while Planwise was drawing this page. Your unsaved text is kept in this browser. Try again;
        if it keeps happening, tell a Planwise admin which page you were on.
        <AlertActions>
          <Button size="sm" variant="outline" onClick={again}>
            Try again
          </Button>
          <Button asChild size="sm" variant="ghost">
            <Link href={portal ? "/portal" : "/"}>{portal ? "Go to the help portal" : "Go to Home"}</Link>
          </Button>
        </AlertActions>
      </Alert>
    </div>
  );
}

/** An address that matches no page. The title is the page's one <h1>. */
export function RouteNotFound({ portal = false }: { portal?: boolean }) {
  return (
    <EmptyState
      icon={<CompassIcon />}
      title="Page not found"
      headingLevel="h1"
      action={
        <div className="flex flex-wrap justify-center gap-2">
          <Button asChild variant="outline">
            <Link href={portal ? "/portal/tickets" : "/projects"}>{portal ? "See my tickets" : "See projects"}</Link>
          </Button>
          <Button asChild>
            <Link href={portal ? "/portal" : "/"}>{portal ? "Go to the help portal" : "Go to Home"}</Link>
          </Button>
        </div>
      }
    >
      There is no Planwise page at this address. The link may be mistyped, or the page may have been moved.
    </EmptyState>
  );
}

/**
 * The frame around the not-found page: the app's for staff, the help portal's for a portal-only
 * account (which never sees the app's menu). Inside a SessionProvider.
 */
export function NotFoundFrame({ sidebarOpen }: { sidebarOpen: boolean }) {
  const me = useMe();
  const portal = me.user.account_type === "requester";
  const frame = (page: ReactNode) =>
    portal ? (
      <PortalShell defaultSidebarOpen={sidebarOpen}>{page}</PortalShell>
    ) : (
      <AppShell actions={<CreateButton />} defaultSidebarOpen={sidebarOpen}>
        {page}
      </AppShell>
    );
  return frame(<RouteNotFound portal={portal} />);
}
