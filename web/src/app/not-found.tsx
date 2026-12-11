import { AppShell } from "@/components/app-shell";
import { CreateButton } from "@/components/issue/create-dialog";
import { RouteNotFound } from "@/components/route-error";
import { SessionProvider } from "@/components/session";

/**
 * An address that matches no page (a mistyped link such as /p/KEY/bord). Shown inside the
 * app shell, so the menu is there and there is a way on; someone who is not signed in is
 * sent to the sign-in page by the session provider, as on any other page.
 */
export default function NotFound() {
  return (
    <SessionProvider>
      <AppShell actions={<CreateButton />}>
        <RouteNotFound />
      </AppShell>
    </SessionProvider>
  );
}
