"use client";

import { useRouter } from "next/navigation";
import { useEffect, type ReactNode } from "react";

import { Skeleton } from "@/components/ui/skeleton";
import { useMe } from "@/components/session";

/**
 * Portal-only (requester) accounts can't use the internal app: the API refuses them, so send
 * them to the help portal instead of showing pages that can't load.
 */
export function StaffOnly({ children }: { children: ReactNode }) {
  const me = useMe();
  const router = useRouter();
  const requester = me.user.account_type === "requester";

  useEffect(() => {
    if (requester) router.replace("/portal");
  }, [requester, router]);

  if (requester) {
    return (
      <main className="mx-auto flex min-h-dvh w-full max-w-3xl flex-col gap-4 p-6 pt-20">
        {/* A moment at most: the shape of the portal's first page, so nothing jumps. */}
        <div role="status" aria-busy="true" className="flex flex-col gap-4">
          <span className="sr-only">Opening the help portal</span>
          <Skeleton className="h-8 w-64 max-w-full" />
          <Skeleton className="h-4 w-96 max-w-full" />
          <div className="mt-2 grid gap-3 sm:grid-cols-2">
            <Skeleton className="h-20 rounded-lg" />
            <Skeleton className="h-20 rounded-lg" />
          </div>
        </div>
      </main>
    );
  }
  return <>{children}</>;
}
