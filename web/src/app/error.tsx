"use client";

import { RouteError } from "@/components/route-error";

/** A screen outside the signed-in app (sign in, accept, reset) failed while drawing. */
export default function AppError({ error, retry }: { error: unknown; retry: () => void }) {
  return (
    <main className="flex min-h-dvh items-center justify-center">
      <RouteError error={error} retry={retry} />
    </main>
  );
}
