"use client";

import { useParams } from "next/navigation";

import { PortalTicketView } from "@/components/tickets/portal-ticket";

export default function PortalTicketPage() {
  const params = useParams<{ issueKey: string }>();
  return <PortalTicketView issueKey={decodeURIComponent(params.issueKey).toUpperCase()} />;
}
