"use client";

import { RouteError } from "@/components/route-error";

/** A page of the help portal failed while drawing: the portal's menu and the session stay. */
export default function PortalError({ error, retry }: { error: unknown; retry: () => void }) {
  return <RouteError error={error} retry={retry} portal />;
}
