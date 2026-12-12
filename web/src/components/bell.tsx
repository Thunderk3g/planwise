"use client";

import { type InfiniteData, useInfiniteQuery, useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import Link from "next/link";
import { useRouter } from "next/navigation";
import { useEffect, useRef, useState } from "react";

import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { apiGet, apiPost } from "@/lib/api";
import { relativeTime } from "@/lib/format";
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

/** `allHref`: where "See all notifications" goes (the help portal has its own page). */
export function Bell({ allHref = "/notifications" }: { allHref?: string }) {
  const router = useRouter();
  const queryClient = useQueryClient();
  const [open, setOpen] = useState(false);
  const ref = useRef<HTMLDivElement>(null);
  const count = useQuery({
    queryKey: ["notifications", "count"],
    queryFn: () => apiGet<{ unread: number }>("/notifications/unread-count"),
    refetchInterval: pollEvery(60_000),
  });
  const list = useQuery({
    queryKey: ["notifications", "latest"],
    queryFn: () => apiGet<NotificationPage>("/notifications?limit=15"),
    enabled: open,
  });
  const markRead = useMarkRead();
  const readAll = useMutation({
    mutationFn: () => apiPost("/notifications/read-all"),
    onSuccess: () => void queryClient.invalidateQueries({ queryKey: ["notifications"] }),
  });

  useEffect(() => {
    if (!open) return;
    const close = (event: MouseEvent) => {
      if (ref.current && !ref.current.contains(event.target as Node)) setOpen(false);
    };
    const onKey = (event: KeyboardEvent) => event.key === "Escape" && setOpen(false);
    document.addEventListener("mousedown", close);
    document.addEventListener("keydown", onKey);
    return () => {
      document.removeEventListener("mousedown", close);
      document.removeEventListener("keydown", onKey);
    };
  }, [open]);

  const unread = count.data?.unread ?? 0;
  const go = (item: NotificationItem) => {
    setOpen(false);
    if (!item.read_at) markRead.mutate(item.id);
    router.push(item.link);
  };

  return (
    <div className="relative" ref={ref}>
      <Button
        variant="ghost"
        size="icon"
        aria-label={unread ? `Notifications, ${unread} unread` : "Notifications"}
        aria-expanded={open}
        onClick={() => setOpen((o) => !o)}
        className="relative"
      >
        <span aria-hidden className="text-lg">
          🔔
        </span>
        {unread ? (
          <span aria-hidden className="absolute -right-0.5 -top-0.5 min-w-5 rounded-full bg-danger px-1 text-center text-[11px] font-bold leading-5 text-white">
            {unread > 99 ? "99+" : unread}
          </span>
        ) : null}
      </Button>
      {open ? (
        <div className="absolute right-0 z-40 mt-2 w-[min(24rem,calc(100vw-1.5rem))] rounded-md border bg-card shadow-lg" role="dialog" aria-label="Notifications">
          <div className="flex items-center justify-between border-b px-3 py-2">
            <span className="font-semibold">Notifications</span>
            {unread ? (
              <Button variant="link" size="sm" className="text-xs" onClick={() => readAll.mutate()}>
                Mark all as read
              </Button>
            ) : null}
          </div>
          <ul className="max-h-96 overflow-y-auto">
            {list.isPending ? (
              <li className="px-3 py-4 text-sm text-muted-foreground">Loading…</li>
            ) : (list.data?.items ?? []).length === 0 ? (
              <li className="px-3 py-6 text-center text-sm text-muted-foreground">You&apos;re all caught up.</li>
            ) : (
              list.data!.items.map((item) => <BellItem key={item.id} item={item} onOpen={go} />)
            )}
          </ul>
          <Link href={allHref} className="block border-t px-3 py-2 text-center text-sm hover:bg-accent" onClick={() => setOpen(false)}>
            See all notifications
          </Link>
        </div>
      ) : null}
    </div>
  );
}

export function BellItem({ item, onOpen }: { item: NotificationItem; onOpen: (item: NotificationItem) => void }) {
  const tag = TICKET_NOTIFICATION_TAG[item.kind];
  return (
    <li>
      <button
        type="button"
        onClick={() => onOpen(item)}
        className={cn("flex w-full flex-col gap-0.5 px-3 py-2 text-left text-sm hover:bg-accent", !item.read_at && "bg-accent/40")}
      >
        <span className={cn(!item.read_at && "font-medium")}>
          {!item.read_at ? <span className="mr-1 inline-block h-2 w-2 rounded-full bg-primary" aria-label="Unread" /> : null}
          {tag ? (
            <Badge tone={tag.tone} className="mr-1.5 align-middle">
              {tag.label}
            </Badge>
          ) : null}
          {item.text}
        </span>
        <span className="text-xs text-muted-foreground">{relativeTime(item.created_at)}</span>
      </button>
    </li>
  );
}

export function NotificationList() {
  const router = useRouter();
  const [unreadOnly, setUnreadOnly] = useState(false);
  const markRead = useMarkRead();
  const query = useInfiniteQuery({
    queryKey: ["notifications", "all", unreadOnly],
    queryFn: ({ pageParam }) =>
      apiGet<NotificationPage>(`/notifications?unread_only=${unreadOnly}${pageParam ? `&before=${encodeURIComponent(pageParam)}` : ""}`),
    initialPageParam: "",
    getNextPageParam: (last) => last.next_cursor ?? undefined,
  });
  const items = query.data?.pages.flatMap((p) => p.items) ?? [];
  return (
    <div className="flex flex-col gap-3">
      <label className="flex items-center gap-2 text-sm">
        <input type="checkbox" checked={unreadOnly} onChange={(e) => setUnreadOnly(e.target.checked)} /> Only unread
      </label>
      {query.isPending ? (
        <p role="status">Loading…</p>
      ) : items.length === 0 ? (
        <p className="text-muted-foreground">Nothing here.</p>
      ) : (
        <ul className="divide-y rounded-lg border bg-card">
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
        <Button variant="outline" className="self-center" onClick={() => void query.fetchNextPage()}>
          Load more
        </Button>
      ) : null}
    </div>
  );
}
