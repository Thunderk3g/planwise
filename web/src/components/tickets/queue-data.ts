"use client";

import { useInfiniteQuery, useQuery } from "@tanstack/react-query";
import { useEffect, useRef, useState } from "react";

import { apiGet } from "@/lib/api";
import { pollEvery } from "@/lib/polling";
import { queueRows, queueSignature } from "@/lib/tickets";
import type { QueuePage, QueueView } from "@/lib/types";

export type QueueFilters = { view: QueueView; requestType: string; clientId: string; level: string };

const FIRST_PAGE_EVERY_MS = 60_000;
const LATER_PAGES_EVERY_MS = 5 * 60_000;

function queuePath(projectKey: string, filters: QueueFilters, cursor: string): string {
  const search = new URLSearchParams({ view: filters.view });
  if (filters.requestType) search.set("request_type_id", filters.requestType);
  if (filters.clientId) search.set("client_id", filters.clientId);
  if (filters.level) search.set("level", filters.level);
  if (cursor) search.set("cursor", cursor);
  return `/projects/${encodeURIComponent(projectKey)}/queue?${search.toString()}`;
}

/**
 * A desk's queue: the counts for the view buttons and the tickets, most urgent first.
 *
 * Every minute only the first page is asked for (it carries the counts). The pages loaded
 * with "Load more" used to be fetched again every minute too, one request each. They are now
 * fetched again when the first page or the counts show that something moved, and otherwise
 * every five minutes, so what is further down is never older than that.
 *
 * Both queries are under ["queue", projectKey], which is what a change to a ticket invalidates.
 */
export function useQueue(projectKey: string, filters: QueueFilters) {
  const key = ["queue", projectKey, filters.view, filters.requestType, filters.clientId, filters.level] as const;
  const scope = key.join("|");
  const first = useQuery({
    queryKey: [...key, "first"],
    queryFn: () => apiGet<QueuePage>(queuePath(projectKey, filters, "")),
    // A failed refresh slows the polling down; it never stops it.
    refetchInterval: pollEvery(FIRST_PAGE_EVERY_MS),
  });

  // "Load more" was pressed for these filters (another view starts with one page again).
  const [moreFor, setMoreFor] = useState<string | null>(null);
  const second = first.data?.next_cursor ?? "";
  const wantMore = moreFor === scope && second !== "";
  const more = useInfiniteQuery({
    queryKey: [...key, "more"],
    queryFn: ({ pageParam }) => apiGet<QueuePage>(queuePath(projectKey, filters, pageParam)),
    initialPageParam: second,
    getNextPageParam: (last) => last.next_cursor ?? undefined,
    enabled: wantMore,
    refetchInterval: pollEvery(LATER_PAGES_EVERY_MS),
  });
  const later = wantMore ? (more.data?.pages ?? []) : [];

  // The first page or the counts moved: the pages after it are out of step with it now.
  const signature = queueSignature(first.data);
  const laterLoaded = later.length > 0;
  const refetchMore = more.refetch;
  const seen = useRef({ scope, signature });
  useEffect(() => {
    const before = seen.current;
    seen.current = { scope, signature };
    if (before.scope === scope && before.signature && signature && before.signature !== signature && laterLoaded) {
      // (A fetch of those pages that is already on its way is not started again.)
      void refetchMore({ cancelRefetch: false });
    }
  }, [scope, signature, laterLoaded, refetchMore]);

  return {
    counts: first.data?.counts,
    items: queueRows(first.data, later),
    isPending: first.isPending,
    /** The first page has arrived at least once: there is a queue to show, even if a refresh failed. */
    loaded: first.data !== undefined,
    error: first.error ?? (wantMore ? more.error : null),
    hasMore: laterLoaded ? !!later[later.length - 1].next_cursor : second !== "",
    loadingMore: wantMore && (more.isLoading || more.isFetchingNextPage),
    /** Ask for the first page again now (the "Try again" of the error screen). */
    retry: () => void first.refetch(),
    loadMore: () => {
      if (!wantMore) setMoreFor(scope);
      else if (more.data) void more.fetchNextPage();
      else void more.refetch();
    },
  };
}
