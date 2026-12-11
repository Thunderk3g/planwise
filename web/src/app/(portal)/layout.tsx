import { cookies } from "next/headers";
import type { ReactNode } from "react";

import { SessionProvider } from "@/components/session";
import { PortalShell } from "@/components/tickets/portal-shell";

export default async function PortalLayout({ children }: { children: ReactNode }) {
  // The side menu remembers whether it was folded to icons, as in the app (components/ui/sidebar.tsx).
  const sidebarOpen = (await cookies()).get("planwise_sidebar")?.value !== "false";
  return (
    <SessionProvider>
      <PortalShell defaultSidebarOpen={sidebarOpen}>{children}</PortalShell>
    </SessionProvider>
  );
}
