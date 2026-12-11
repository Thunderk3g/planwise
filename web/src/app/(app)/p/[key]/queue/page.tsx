"use client";

import { useInfiniteQuery } from "@tanstack/react-query";
import Link from "next/link";
import { usePathname, useRouter, useSearchParams } from "next/navigation";

import { IssueLink, Person, PriorityIcon, StatusBadge } from "@/components/issue/bits";
import { EmptyState, ErrorState, Loading } from "@/components/page";
import { useProject } from "@/components/project/context";
import { SlaBadge, WaitingOnBadge } from "@/components/tickets/bits";
import { useClients } from "@/components/tickets/client-data";
import { useServiceDesk } from "@/components/tickets/desk-data";
import { Alert } from "@/components/ui/alert";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Select } from "@/components/ui/input";
import { apiGet } from "@/lib/api";
import { relativeTime } from "@/lib/format";
import { pollEvery } from "@/lib/polling";
import { NO_CLIENT, QUEUE_VIEWS, SUPPORT_LEVELS, clientName } from "@/lib/tickets";
import type { ClientRef, QueueItem, QueuePage, QueueView, SupportLevel } from "@/lib/types";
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
  const clientId = params.get("client_id") ?? "";
  const levelParam = params.get("level") ?? "";
  const level = SUPPORT_LEVELS.includes(levelParam as SupportLevel) ? levelParam : "";
  const filtered = !!(requestType || clientId || level);
  const desk = useServiceDesk(project.key);
  const clients = useClients();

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
    queryKey: ["queue", project.key, view, requestType, clientId, level],
    queryFn: ({ pageParam }) => {
      const search = new URLSearchParams({ view });
      if (requestType) search.set("request_type_id", requestType);
      if (clientId) search.set("client_id", clientId);
      if (level) search.set("level", level);
      if (pageParam) search.set("cursor", pageParam);
      return apiGet<QueuePage>(`/projects/${encodeURIComponent(project.key)}/queue?${search.toString()}`);
    },
    initialPageParam: "",
    getNextPageParam: (last) => last.next_cursor ?? undefined,
    // A failed refresh slows the polling down; it never stops it.
    refetchInterval: pollEvery(60_000),
  });
  const counts = query.data?.pages[0]?.counts;
  const items = query.data?.pages.flatMap((p) => p.items) ?? [];
  const types = desk.data?.request_types ?? [];
  // A client in the link (for example from the support overview) that is not in the active list.
  const clientChoices: ClientRef[] = [...(clients.data ?? [])];
  const linkedClient = items.find((item) => item.ticket.client?.id === clientId)?.ticket.client;
  if (clientId && clientId !== NO_CLIENT && !clientChoices.some((c) => c.id === clientId)) {
    clientChoices.push({ id: clientId, name: linkedClient?.name ?? "Chosen client" });
  }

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
                      item.value === "breached" && count > 0 && "bg-danger/15 font-medium text-danger",
                    )}
                  >
                    {count}
                  </span>
                ) : null}
              </button>
            );
          })}
        </nav>
        <div className="flex flex-wrap items-end gap-3">
          <label className="flex flex-col gap-1 text-xs font-medium text-muted-foreground">
            Request type
            <Select className="h-9 w-48 text-foreground" value={requestType} onChange={(e) => setParam({ request_type_id: e.target.value })}>
              <option value="">All types</option>
              {types.map((type) => (
                <option key={type.id} value={type.id}>
                  {type.name}
                  {type.is_active ? "" : " (inactive)"}
                </option>
              ))}
            </Select>
          </label>
          <label className="flex flex-col gap-1 text-xs font-medium text-muted-foreground">
            Client
            <Select className="h-9 w-44 text-foreground" value={clientId} onChange={(e) => setParam({ client_id: e.target.value })}>
              <option value="">All clients</option>
              <option value={NO_CLIENT}>No client</option>
              {clientChoices.map((client) => (
                <option key={client.id} value={client.id}>
                  {client.name}
                </option>
              ))}
            </Select>
          </label>
          <label className="flex flex-col gap-1 text-xs font-medium text-muted-foreground">
            Level
            <Select className="h-9 w-32 text-foreground" value={level} onChange={(e) => setParam({ level: e.target.value })}>
              <option value="">All levels</option>
              {SUPPORT_LEVELS.map((value) => (
                <option key={value} value={value}>
                  {value}
                </option>
              ))}
            </Select>
          </label>
          {filtered ? (
            <Button variant="ghost" size="sm" onClick={() => setParam({ request_type_id: "", client_id: "", level: "" })}>
              Clear filters
            </Button>
          ) : null}
        </div>
      </div>
      {query.error && query.data ? (
        <Alert tone="warn">
          Can&apos;t refresh the queue right now. Planwise keeps trying; what you see may be out of date.
        </Alert>
      ) : null}
      {query.isPending ? (
        <Loading />
      ) : !query.data ? (
        // A failed refresh must not take a loaded queue away: only a queue that never loaded shows the error.
        <ErrorState error={query.error} />
      ) : items.length === 0 ? (
        <EmptyState title={filtered ? "Nothing matches these filters" : "Nothing here"}>{EMPTY[view]}</EmptyState>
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
      <div className="relative hidden overflow-x-auto rounded-lg border md:block">
        <table className="w-full text-left text-sm">
          <caption className="sr-only">Tickets, most urgent first</caption>
          <thead className="bg-muted/50 text-muted-foreground">
            <tr>
              <th scope="col" className="w-24 px-3 py-2 font-medium">Key</th>
              <th scope="col" className="px-3 py-2 font-medium">Request</th>
              <th scope="col" className="w-40 px-3 py-2 font-medium">Requester and client</th>
              <th scope="col" className="w-16 px-3 py-2 font-medium">Level</th>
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
                <td className="px-3 py-2">
                  {ticket.requester.display_name}
                  <div className="text-xs text-muted-foreground">{clientName(ticket.client)}</div>
                </td>
                <td className="px-3 py-2">
                  <LevelBadge level={ticket.level} />
                </td>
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
              <span className="flex items-center gap-1.5">
                <LevelBadge level={ticket.level} />
                <StatusBadge status={issue.status} />
              </span>
            </div>
            <IssueLink issueKey={issue.key} className="font-medium">
              {issue.title}
            </IssueLink>
            <div className="text-sm text-muted-foreground">
              {ticket.requester.display_name} · {clientName(ticket.client)}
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

function LevelBadge({ level }: { level: SupportLevel }) {
  return (
    <Badge title={`Support level ${level}`}>
      <span className="sr-only">Level </span>
      {level}
    </Badge>
  );
}
