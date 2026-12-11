import { cookies } from "next/headers";

import { NotFoundFrame } from "@/components/route-error";
import { SessionProvider } from "@/components/session";

/**
 * An address that matches no page (a mistyped link such as /p/KEY/bord). Shown inside the
 * shell, so the menu is there and there is a way on; someone who is not signed in is sent to
 * the sign-in page by the session provider, as on any other page.
 */
export default async function NotFound() {
  const sidebarOpen = (await cookies()).get("planwise_sidebar")?.value !== "false";
  return (
    <SessionProvider>
      <NotFoundFrame sidebarOpen={sidebarOpen} />
    </SessionProvider>
  );
}
