"use client";

import { type InfiniteData, useInfiniteQuery, useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { BellIcon, BellOffIcon, CheckCheckIcon } from "lucide-react";
import Link from "next/link";
import { useRouter } from "next/navigation";
import { useState } from "react";

import { SwitchField } from "@/components/form";
import { EmptyState, ErrorState, ListSkeleton } from "@/components/page";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Popover, PopoverContent, PopoverTrigger } from "@/components/ui/popover";
import { Skeleton } from "@/components/ui/skeleton";
import { apiGet, apiPost } from "@/lib/api";
import { formatDateTime, relativeTime } from "@/lib/format";
import { notify } from "@/lib/notify";
import { pollEvery } from "@/lib/polling";
import { TICKET_NOTIFICATION_TAG } from "@/lib/tickets";
import type { NotificationItem, NotificationPage } from "@/lib/types";
import { cn } from "@/lib/utils";

export function useMarkRead() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (id: string) => apiPost(`/notifications/${id}/read`),
    // Mark the item in the lists already loaded instead of fetching every loaded page again;
    // only the unread count is asked for. The lists are refreshed the next time they are opened.
    onSuccess: (_data, id) => {
      const at = new Date().toISOString();
      const mark = (page: NotificationPage): NotificationPage => ({
        ...page,
        items: page.items.map((item) => (item.id === id && !item.read_at ? { ...item, read_at: at } : item)),
      });
      queryClient.setQueriesData<NotificationPage>({ queryKey: ["notifications", "latest"] }, (page) => page && mark(page));
      queryClient.setQueriesData<InfiniteData<NotificationPage>>(
        { queryKey: ["notifications", "all"] },
        (data) => data && { ...data, pages: data.pages.map(mark) },
      );
      void queryClient.invalidateQueries({ queryKey: ["notifications"], refetchType: "none" });
      void queryClient.invalidateQueries({ queryKey: ["notifications", "count"] });
    },
  });
}

function useReadAll() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: () => apiPost("/notifications/read-all"),
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: ["notifications"] });
      notify.success("All notifications marked as read.");
    },
    onError: (error) => notify.error(error),
  });
}

function useUnreadCount() {
  return useQuery({
    queryKey: ["notifications", "count"],
    queryFn: () => apiGet<{ unread: number }>("/notifications/unread-count"),
    refetchInterval: pollEvery(60_000),
  });
}

/**
 * The bell in the top bar: the unread count, and the latest notifications in a pop-up.
 * `allHref`: where "See all notifications" goes (the help portal has its own page).
 */
export function Bell({ allHref = "/notifications" }: { allHref?: string }) {
  const router = useRouter();
  const [open, setOpen] = useState(false);
  const count = useUnreadCount();
  const list = useQuery({
    queryKey: ["notifications", "latest"],
    queryFn: () => apiGet<NotificationPage>("/notifications?limit=15"),
    enabled: open,
  });
  const markRead = useMarkRead();
  const readAll = useReadAll();

  const unread = count.data?.unread ?? 0;
  const go = (item: NotificationItem) => {
    setOpen(false);
    if (!item.read_at) markRead.mutate(item.id);
    router.push(item.link);
  };
  const items = list.data?.items ?? [];

  return (
    <Popover open={open} onOpenChange={setOpen}>
      <PopoverTrigger asChild>
        <Button variant="ghost" size="icon" aria-label={unread ? `Notifications, ${unread} unread` : "Notifications"} className="relative">
          <BellIcon aria-hidden className="size-[18px]" />
          {unread ? (
            <span aria-hidden className="absolute -top-0.5 -right-0.5 min-w-5 rounded-full bg-destructive px-1 text-center text-[11px] leading-5 font-bold text-white dark:bg-[#b3362c]">
              {unread > 99 ? "99+" : unread}
            </span>
          ) : null}
        </Button>
      </PopoverTrigger>
      <PopoverContent align="end" aria-label="Notifications" className="flex w-[min(24rem,calc(100vw-1.5rem))] flex-col gap-0 p-0">
        <div className="flex min-h-11 items-center justify-between gap-2 border-b px-3 py-1.5">
          <h2 className="font-semibold">Notifications</h2>
          {unread ? (
            <Button variant="ghost" size="sm" disabled={readAll.isPending} onClick={() => readAll.mutate()}>
              <CheckCheckIcon aria-hidden />
              Mark all as read
            </Button>
          ) : null}
        </div>
        {list.isPending ? (
          <div role="status" className="flex flex-col gap-3 px-3 py-3">
            <span className="sr-only">Loading notifications</span>
            <Skeleton className="h-4 w-4/5" />
            <Skeleton className="h-4 w-3/5" />
            <Skeleton className="h-4 w-2/3" />
          </div>
        ) : list.error ? (
          <ErrorState error={list.error} onRetry={() => void list.refetch()} className="m-3" />
        ) : items.length === 0 ? (
          <p className="px-3 py-8 text-center text-sm text-muted-foreground">You&apos;re all caught up.</p>
        ) : (
          <ul className="max-h-[min(24rem,60dvh)] divide-y overflow-y-auto">
            {items.map((item) => (
              <BellItem key={item.id} item={item} onOpen={go} />
            ))}
          </ul>
        )}
        <Link
          href={allHref}
          className="rounded-b-md border-t px-3 py-2.5 text-center text-sm font-medium text-primary outline-none hover:bg-accent focus-visible:ring-[3px] focus-visible:ring-ring/50 focus-visible:ring-inset"
          onClick={() => setOpen(false)}
        >
          See all notifications
        </Link>
      </PopoverContent>
    </Popover>
  );
}

/** One notification: a button that opens what it is about. Unread ones have a dot and bolder text. */
export function BellItem({ item, onOpen }: { item: NotificationItem; onOpen: (item: NotificationItem) => void }) {
  const unread = !item.read_at;
  // Help-desk kinds (a new ticket, a reply, an SLA breach) carry a short tag before the text.
  const tag = TICKET_NOTIFICATION_TAG[item.kind];
  return (
    <li>
      <button
        type="button"
        onClick={() => onOpen(item)}
        className={cn(
          "flex w-full items-start gap-2.5 px-3 py-2.5 text-left text-sm outline-none hover:bg-accent focus-visible:bg-accent focus-visible:ring-[3px] focus-visible:ring-ring/50 focus-visible:ring-inset",
          unread && "bg-selected/50",
        )}
      >
        <span className="flex h-5 w-2 shrink-0 items-center">
          {unread ? <span role="img" aria-label="Unread" className="size-2 rounded-full bg-primary" /> : null}
        </span>
        <span className="flex min-w-0 flex-col gap-0.5">
          <span className={cn("break-words", unread && "font-medium")}>
            {tag ? (
              <Badge variant={tag.tone} className="mr-1.5 align-middle">
                {tag.label}
              </Badge>
            ) : null}
            {item.text}
          </span>
          <time dateTime={item.created_at} title={formatDateTime(item.created_at)} className="text-xs text-muted-foreground">
            {relativeTime(item.created_at)}
          </time>
        </span>
      </button>
    </li>
  );
}

/** The Notifications page: everything, newest first, with "Only unread" and "Mark all as read". */
export function NotificationList() {
  const router = useRouter();
  const [unreadOnly, setUnreadOnly] = useState(false);
  const markRead = useMarkRead();
  const readAll = useReadAll();
  const count = useUnreadCount();
  const query = useInfiniteQuery({
    queryKey: ["notifications", "all", unreadOnly],
    queryFn: ({ pageParam }) =>
      apiGet<NotificationPage>(`/notifications?unread_only=${unreadOnly}${pageParam ? `&before=${encodeURIComponent(pageParam)}` : ""}`),
    initialPageParam: "",
    getNextPageParam: (last) => last.next_cursor ?? undefined,
  });
  const items = query.data?.pages.flatMap((p) => p.items) ?? [];
  const unread = count.data?.unread ?? 0;
  return (
    <div className="flex max-w-3xl flex-col gap-3">
      <div className="flex min-h-9 flex-wrap items-center justify-between gap-x-4 gap-y-2">
        <SwitchField label="Only unread" checked={unreadOnly} onCheckedChange={setUnreadOnly} />
        {unread ? (
          <Button variant="outline" size="sm" disabled={readAll.isPending} onClick={() => readAll.mutate()}>
            <CheckCheckIcon aria-hidden />
            Mark all as read
          </Button>
        ) : null}
      </div>
      {query.isPending ? (
        <ListSkeleton rows={6} />
      ) : query.error ? (
        <ErrorState error={query.error} onRetry={() => void query.refetch()} />
      ) : items.length === 0 ? (
        <EmptyState icon={<BellOffIcon />} title={unreadOnly ? "Nothing unread" : "No notifications yet"}>
          {unreadOnly
            ? "You have read everything. Turn off “Only unread” to see earlier notifications."
            : "You'll be told here when someone assigns you a task, mentions you, or changes something you follow."}
        </EmptyState>
      ) : (
        <ul className="divide-y overflow-hidden rounded-lg border bg-card">
          {items.map((item) => (
            <BellItem
              key={item.id}
              item={item}
              onOpen={(n) => {
                if (!n.read_at) markRead.mutate(n.id);
                router.push(n.link);
              }}
            />
          ))}
        </ul>
      )}
      {query.hasNextPage ? (
        <Button variant="outline" className="self-center" disabled={query.isFetchingNextPage} onClick={() => void query.fetchNextPage()}>
          {query.isFetchingNextPage ? "Loading…" : "Load more"}
        </Button>
      ) : null}
    </div>
  );
}
