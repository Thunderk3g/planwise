"use client";

import { useInfiniteQuery } from "@tanstack/react-query";
import Link from "next/link";
import { usePathname, useRouter, useSearchParams } from "next/navigation";

import { IssueLink, Person, PriorityIcon, StatusBadge } from "@/components/issue/bits";
import { EmptyState, ErrorState, Loading } from "@/components/page";
import { useProject } from "@/components/project/context";
import { SlaBadge, WaitingOnBadge } from "@/components/tickets/bits";
import { useServiceDesk } from "@/components/tickets/desk-data";
import { Alert } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { Select } from "@/components/ui/input";
import { apiGet } from "@/lib/api";
import { relativeTime } from "@/lib/format";
import { QUEUE_VIEWS } from "@/lib/tickets";
import type { QueueItem, QueuePage, QueueView } from "@/lib/types";
import { cn } from "@/lib/utils";

const EMPTY: Record<QueueView, string> = {
  open: "No open tickets. Nice work.",
  unassigned: "Every open ticket has someone on it.",
  mine: "No open tickets are assigned to you.",
  breached: "No ticket has missed its SLA target.",
  waiting_on_requester: "No ticket is waiting on a requester.",
  resolved: "No resolved tickets yet.",
};

export default function QueuePage() {
  const { project, isAdmin } = useProject();
  const router = useRouter();
  const pathname = usePathname();
  const params = useSearchParams();
  const view = (QUEUE_VIEWS.find((v) => v.value === params.get("view"))?.value ?? "open") as QueueView;
  const requestType = params.get("request_type_id") ?? "";
  const desk = useServiceDesk(project.key);

  const setParam = (changes: Record<string, string>) => {
    const next = new URLSearchParams(params);
    for (const [name, value] of Object.entries(changes)) {
      if (value) next.set(name, value);
      else next.delete(name);
    }
    const search = next.toString();
    router.replace(search ? `${pathname}?${search}` : pathname, { scroll: false });
  };

  const query = useInfiniteQuery({
    queryKey: ["queue", project.key, view, requestType],
    queryFn: ({ pageParam }) => {
      const search = new URLSearchParams({ view });
      if (requestType) search.set("request_type_id", requestType);
      if (pageParam) search.set("cursor", pageParam);
      return apiGet<QueuePage>(`/projects/${encodeURIComponent(project.key)}/queue?${search.toString()}`);
    },
    initialPageParam: "",
    getNextPageParam: (last) => last.next_cursor ?? undefined,
    refetchInterval: 60_000,
  });
  const counts = query.data?.pages[0]?.counts;
  const items = query.data?.pages.flatMap((p) => p.items) ?? [];
  const types = desk.data?.request_types ?? [];

  return (
    <div className="flex flex-col gap-4">
      {!project.service_desk_enabled ? (
        <Alert tone="info">
          The help portal is off for this project, so no new tickets arrive.
          {isAdmin ? (
            <>
              {" "}
              <Link href={`/p/${project.key}/settings?tab=service-desk`} className="font-medium underline">
                Turn it on in Settings
              </Link>
            </>
          ) : null}
        </Alert>
      ) : null}
      <div className="flex flex-wrap items-end justify-between gap-3">
        <nav aria-label="Queue views" className="-mx-1 flex flex-wrap gap-1">
          {QUEUE_VIEWS.map((item) => {
            const count = item.value === "resolved" ? undefined : counts?.[item.value];
            const active = item.value === view;
            return (
              <button
                key={item.value}
                type="button"
                aria-pressed={active}
                onClick={() => setParam({ view: item.value === "open" ? "" : item.value })}
                className={cn(
                  "inline-flex items-center gap-1.5 rounded-md px-3 py-1.5 text-sm text-muted-foreground hover:bg-accent hover:text-foreground",
                  active && "bg-accent font-medium text-foreground",
                )}
              >
                {item.label}
                {count !== undefined ? (
                  <span
                    className={cn(
                      "rounded-full bg-muted px-1.5 text-xs tabular-nums",
                      item.value === "breached" && count > 0 && "bg-red-100 text-red-900 dark:bg-red-900 dark:text-red-100",
                    )}
                  >
                    {count}
                  </span>
                ) : null}
              </button>
            );
          })}
        </nav>
        <label className="flex items-center gap-2 text-sm">
          <span className="text-muted-foreground">Request type</span>
          <Select className="h-9 w-52" value={requestType} onChange={(e) => setParam({ request_type_id: e.target.value })}>
            <option value="">All types</option>
            {types.map((type) => (
              <option key={type.id} value={type.id}>
                {type.name}
                {type.is_active ? "" : " (inactive)"}
              </option>
            ))}
          </Select>
        </label>
      </div>
      {query.isPending ? (
        <Loading />
      ) : query.error ? (
        <ErrorState error={query.error} />
      ) : items.length === 0 ? (
        <EmptyState title={requestType ? "Nothing matches this filter" : "Nothing here"}>{EMPTY[view]}</EmptyState>
      ) : (
        <>
          <QueueTable items={items} />
          {query.hasNextPage ? (
            <Button variant="outline" className="self-center" disabled={query.isFetchingNextPage} onClick={() => void query.fetchNextPage()}>
              {query.isFetchingNextPage ? "Loading…" : "Load more"}
            </Button>
          ) : null}
        </>
      )}
    </div>
  );
}

function QueueTable({ items }: { items: QueueItem[] }) {
  return (
    <>
      <div className="hidden overflow-x-auto rounded-lg border md:block">
        <table className="w-full text-left text-sm">
          <caption className="sr-only">Tickets, most urgent first</caption>
          <thead className="bg-muted/50 text-muted-foreground">
            <tr>
              <th scope="col" className="w-24 px-3 py-2 font-medium">Key</th>
              <th scope="col" className="px-3 py-2 font-medium">Request</th>
              <th scope="col" className="w-40 px-3 py-2 font-medium">Requester</th>
              <th scope="col" className="w-40 px-3 py-2 font-medium">Assignee</th>
              <th scope="col" className="w-36 px-3 py-2 font-medium">Status</th>
              <th scope="col" className="w-48 px-3 py-2 font-medium">SLA</th>
            </tr>
          </thead>
          <tbody>
            {items.map(({ issue, ticket }) => (
              <tr key={issue.id} className="border-t align-top hover:bg-accent/50">
                <td className="whitespace-nowrap px-3 py-2 font-mono text-muted-foreground">
                  <PriorityIcon priority={issue.priority} /> <IssueLink issueKey={issue.key} />
                </td>
                <td className="px-3 py-2">
                  <IssueLink issueKey={issue.key} className="font-medium">
                    {issue.title}
                  </IssueLink>
                  <div className="mt-1 flex flex-wrap items-center gap-1.5 text-xs text-muted-foreground">
                    {ticket.request_type ? <span>{ticket.request_type.name}</span> : <span>No request type</span>}
                    <span aria-hidden>·</span>
                    <span>raised {relativeTime(ticket.created_at)}</span>
                  </div>
                </td>
                <td className="px-3 py-2">{ticket.requester.display_name}</td>
                <td className="px-3 py-2">
                  <Person person={issue.assignee} />
                </td>
                <td className="px-3 py-2">
                  <div className="flex flex-col items-start gap-1">
                    <StatusBadge status={issue.status} />
                    {issue.status.category !== "done" ? <WaitingOnBadge waitingOn={ticket.waiting_on} audience="agent" /> : null}
                  </div>
                </td>
                <td className="px-3 py-2">
                  <div className="flex flex-col items-start gap-1">
                    <SlaBadge name="first_response" target={ticket.first_response} />
                    <SlaBadge name="resolution" target={ticket.resolution} />
                  </div>
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
      <ul className="flex flex-col gap-2 md:hidden">
        {items.map(({ issue, ticket }) => (
          <li key={issue.id} className="flex flex-col gap-2 rounded-lg border p-3">
            <div className="flex items-center justify-between gap-2 text-sm">
              <span className="font-mono text-muted-foreground">
                <PriorityIcon priority={issue.priority} /> {issue.key}
              </span>
              <StatusBadge status={issue.status} />
            </div>
            <IssueLink issueKey={issue.key} className="font-medium">
              {issue.title}
            </IssueLink>
            <div className="text-sm text-muted-foreground">
              {ticket.requester.display_name}
              {ticket.request_type ? ` · ${ticket.request_type.name}` : ""}
            </div>
            <div className="flex flex-wrap items-center gap-1.5">
              {issue.status.category !== "done" ? <WaitingOnBadge waitingOn={ticket.waiting_on} audience="agent" /> : null}
              <SlaBadge name="first_response" target={ticket.first_response} />
              <SlaBadge name="resolution" target={ticket.resolution} />
            </div>
            <div className="text-sm">
              <Person person={issue.assignee} />
            </div>
          </li>
        ))}
      </ul>
    </>
  );
}
