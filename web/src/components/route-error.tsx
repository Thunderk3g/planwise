"use client";

/**
 * What a route's error boundary shows when a screen fails while drawing. Text typed before
 * the failure is safe: drafts live in the browser's storage, not in the screen that broke.
 */
import { useQueryClient } from "@tanstack/react-query";
import Link from "next/link";
import { useEffect } from "react";

import { Alert } from "@/components/ui/alert";
import { Button, buttonVariants } from "@/components/ui/button";

export function RouteError({ error, retry }: { error: unknown; retry: () => void }) {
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
    <div className="mx-auto flex max-w-xl flex-col gap-4 p-6">
      <h1 className="text-xl font-bold">This page could not be shown</h1>
      <Alert tone="danger">
        Something went wrong while Planwise was drawing this page. Your unsaved text is kept in this browser. Try again;
        if it keeps happening, tell a Planwise admin which page you were on.
      </Alert>
      <div className="flex flex-wrap gap-2">
        <Button onClick={again}>Try again</Button>
        <Link href="/" className={buttonVariants({ variant: "outline" })}>
          Go to Home
        </Link>
      </div>
    </div>
  );
}

export function RouteNotFound() {
  return (
    <div className="mx-auto flex max-w-xl flex-col gap-4 p-6">
      <h1 className="text-xl font-bold">Page not found</h1>
      <p className="text-muted-foreground">
        There is no Planwise page at this address. The link may be mistyped, or the page may have been moved.
      </p>
      <div className="flex flex-wrap gap-2">
        <Link href="/" className={buttonVariants()}>
          Go to Home
        </Link>
        <Link href="/projects" className={buttonVariants({ variant: "outline" })}>
          See projects
        </Link>
      </div>
    </div>
  );
}
