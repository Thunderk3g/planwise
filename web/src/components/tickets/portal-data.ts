"use client";

import { useQuery } from "@tanstack/react-query";

import { apiGet, apiPost } from "@/lib/api";
import type { PortalDesk, PortalTicket, PortalTicketState, PortalTicketSummary } from "@/lib/types";

export const portalKeys = {
  desks: ["portal", "desks"] as const,
  tickets: (state: PortalTicketState) => ["portal", "tickets", state] as const,
  allTickets: ["portal", "tickets"] as const,
  ticket: (key: string) => ["portal", "ticket", key] as const,
};

export function useDesks() {
  return useQuery({
    queryKey: portalKeys.desks,
    queryFn: () => apiGet<PortalDesk[]>("/portal/desks"),
    staleTime: 60_000,
  });
}

export function useMyTickets(state: PortalTicketState) {
  return useQuery({
    queryKey: portalKeys.tickets(state),
    queryFn: () => apiGet<PortalTicketSummary[]>(`/portal/tickets?state=${state}`),
  });
}

export function usePortalTicket(issueKey: string) {
  return useQuery({
    queryKey: portalKeys.ticket(issueKey),
    queryFn: () => apiGet<PortalTicket>(`/portal/tickets/${encodeURIComponent(issueKey)}`),
  });
}

/** Markdown typed by a desk admin (a request type's form hint), rendered by the server. */
export function useRenderedMarkdown(text: string) {
  return useQuery({
    queryKey: ["markdown", text],
    queryFn: () => apiPost<{ html: string }>("/markdown/preview", { text }),
    enabled: text.trim().length > 0,
    staleTime: Infinity,
  });
}
