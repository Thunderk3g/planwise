import type { ReactNode } from "react";

import { SessionProvider } from "@/components/session";
import { PortalShell } from "@/components/tickets/portal-shell";

export default function PortalLayout({ children }: { children: ReactNode }) {
  return (
    <SessionProvider>
      <PortalShell>{children}</PortalShell>
    </SessionProvider>
  );
}
