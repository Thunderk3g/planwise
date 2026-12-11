"use client";

import { RouteError } from "@/components/route-error";

/** A page inside the app failed while drawing: the menu and the session stay, only the page is replaced. */
export default function PageError({ error, retry }: { error: unknown; retry: () => void }) {
  return <RouteError error={error} retry={retry} />;
}
