"use client";

import { RouteError } from "@/components/route-error";

/** A screen outside the signed-in app (sign in, accept, reset) failed while drawing. */
export default function AppError({ error, retry }: { error: unknown; retry: () => void }) {
  return (
    <main className="mx-auto flex min-h-dvh w-full max-w-3xl flex-col justify-center p-4 sm:p-6">
      <RouteError error={error} retry={retry} />
    </main>
  );
}
