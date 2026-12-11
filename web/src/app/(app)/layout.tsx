import { cookies } from "next/headers";
import type { ReactNode } from "react";

import { AppShell } from "@/components/app-shell";
import { CreateButton } from "@/components/issue/create-dialog";
import { SessionProvider } from "@/components/session";

export default async function SignedInLayout({ children }: { children: ReactNode }) {
  // The side menu remembers whether it was folded to icons (components/ui/sidebar.tsx).
  const sidebarOpen = (await cookies()).get("planwise_sidebar")?.value !== "false";
  return (
    <SessionProvider>
      <AppShell actions={<CreateButton />} defaultSidebarOpen={sidebarOpen}>
        {children}
      </AppShell>
    </SessionProvider>
  );
}
