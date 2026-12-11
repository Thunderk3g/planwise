import type { ReactNode } from "react";

import { AppShell } from "@/components/app-shell";
import { CreateButton } from "@/components/issue/create-dialog";
import { SessionProvider } from "@/components/session";
import { StaffOnly } from "@/components/staff-only";

export default function SignedInLayout({ children }: { children: ReactNode }) {
  return (
    <SessionProvider>
      <StaffOnly>
        <AppShell actions={<CreateButton />}>{children}</AppShell>
      </StaffOnly>
    </SessionProvider>
  );
}
