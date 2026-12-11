"use client";

import { useRouter } from "next/navigation";
import { useEffect, type ReactNode } from "react";

import { Loading } from "@/components/page";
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
      <main className="flex min-h-dvh items-center justify-center p-6">
        <Loading label="Opening the help portal…" />
      </main>
    );
  }
  return <>{children}</>;
}
