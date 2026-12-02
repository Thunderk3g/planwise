import type { ReactNode } from "react";

import { AppShell } from "@/components/app-shell";
import { CreateButton } from "@/components/issue/create-dialog";
import { SessionProvider } from "@/components/session";

export default function SignedInLayout({ children }: { children: ReactNode }) {
  return (
    <SessionProvider>
      <AppShell actions={<CreateButton />}>{children}</AppShell>
    </SessionProvider>
  );
}
