"use client";

import { useInfiniteQuery, useQuery } from "@tanstack/react-query";

import { apiGet, apiPost, request, toApiError } from "@/lib/api";
import { pollEvery } from "@/lib/polling";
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

const TICKETS_PAGE = 50;
type TicketsPage = { items: PortalTicketSummary[]; total: number };

async function fetchMyTickets(state: PortalTicketState, offset: number): Promise<TicketsPage> {
  const response = await request<Response>("GET", `/portal/tickets?state=${state}&limit=${TICKETS_PAGE}&offset=${offset}`, {
    rawResponse: true,
  });
  if (!response.ok) throw await toApiError(response);
  const items = (await response.json()) as PortalTicketSummary[];
  // A server without paging sends no total: what it sent is all there is to read.
  const header = response.headers.get("x-total-count");
  return { items, total: header === null ? offset + items.length : Math.max(Number(header) || 0, offset + items.length) };
}

/**
 * The person's tickets, a page at a time. `total` says how many there are in all (the list
 * used to stop at 500 without saying so), and `loadMore` fetches the next page.
 */
export function useMyTickets(state: PortalTicketState) {
  const query = useInfiniteQuery({
    queryKey: portalKeys.tickets(state),
    queryFn: ({ pageParam }) => fetchMyTickets(state, pageParam),
    initialPageParam: 0,
    getNextPageParam: (last, pages) => {
      const loaded = pages.reduce((count, page) => count + page.items.length, 0);
      return last.items.length > 0 && loaded < last.total ? loaded : undefined;
    },
  });
  const pages = query.data?.pages ?? [];
  // A ticket that moved up between two requests can be on two pages: show it once.
  const seen = new Set<string>();
  const data = pages.flatMap((page) => page.items).filter((ticket) => !seen.has(ticket.key) && seen.add(ticket.key));
  return {
    data,
    total: pages.length ? Math.max(pages[pages.length - 1].total, data.length) : undefined,
    isPending: query.isPending,
    error: query.error,
    hasMore: query.hasNextPage,
    loadingMore: query.isFetchingNextPage,
    loadMore: () => void query.fetchNextPage(),
    refetch: () => query.refetch(),
  };
}

/**
 * One ticket, kept fresh while it is open: the requester is usually waiting for the team's
 * answer on this very page, and used to see it only after going somewhere else and back.
 */
export function usePortalTicket(issueKey: string) {
  return useQuery({
    queryKey: portalKeys.ticket(issueKey),
    queryFn: () => apiGet<PortalTicket>(`/portal/tickets/${encodeURIComponent(issueKey)}`),
    refetchInterval: pollEvery(60_000),
    refetchOnWindowFocus: true,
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
