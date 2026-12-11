"use client";

import { useInfiniteQuery } from "@tanstack/react-query";
import { InboxIcon, XIcon } from "lucide-react";
import Link from "next/link";
import { usePathname, useRouter, useSearchParams } from "next/navigation";

import { DataTable } from "@/components/data-table";
import { FilterBar, FilterSelect } from "@/components/filter-bar";
import { IssueLink, PriorityIcon, StatusBadge } from "@/components/issue/bits";
import { EmptyState, ErrorState, TableSkeleton } from "@/components/page";
import { useProject } from "@/components/project/context";
import { LevelBadge, SlaBadge, WaitingOnBadge } from "@/components/tickets/bits";
import { useClients } from "@/components/tickets/client-data";
import { useServiceDesk } from "@/components/tickets/desk-data";
import { Alert } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { NativeSelect } from "@/components/ui/native-select";
import { Tabs, TabsContent, TabsList, TabsTrigger } from "@/components/ui/tabs";
import { UserAvatar } from "@/components/user-avatar";
import { apiGet } from "@/lib/api";
import { relativeTime } from "@/lib/format";
import { NO_CLIENT, QUEUE_VIEWS, SUPPORT_LEVELS, clientName } from "@/lib/tickets";
import type { Assignee, ClientRef, QueueItem, QueuePage, QueueView, SupportLevel } from "@/lib/types";
import { cn } from "@/lib/utils";

const EMPTY: Record<QueueView, { title: string; text: string }> = {
  open: { title: "No open tickets", text: "Nothing is waiting. New requests from the help portal show up here." },
  unassigned: { title: "Nothing unassigned", text: "Every open ticket has someone on it." },
  mine: { title: "Nothing assigned to you", text: "Take one from “Unassigned”, or ask a colleague to assign you a ticket." },
  breached: { title: "No SLA breached", text: "No open ticket has missed its first response or resolution target." },
  waiting_on_requester: { title: "Nothing waiting on a requester", text: "Tickets move here after the team replies and until the requester answers." },
  resolved: { title: "No resolved tickets yet", text: "Tickets show here once their status is a “done” status." },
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
    refetchInterval: 60_000,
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

  const clearFilters = () => setParam({ request_type_id: "", client_id: "", level: "" });

  return (
    <div className="flex min-w-0 flex-col gap-4">
      {!project.service_desk_enabled ? (
        <Alert variant="info">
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
      {/* The views are tabs of this one page; which one is open is kept in the address (?view=). */}
      <Tabs value={view} onValueChange={(next) => setParam({ view: next === "open" ? "" : next })} className="min-w-0 gap-4">
        <div className="-mx-1 overflow-x-auto px-1 pb-px [scrollbar-width:thin]">
          <TabsList variant="line" aria-label="Queue views" className="w-max min-w-full justify-start border-b">
            {QUEUE_VIEWS.map((item) => {
              const count = item.value === "resolved" ? undefined : counts?.[item.value];
              return (
                <TabsTrigger key={item.value} value={item.value} className="flex-none px-3">
                  {item.label}
                  {count !== undefined ? (
                    <span
                      className={cn(
                        "rounded-full bg-muted px-1.5 text-xs font-normal text-muted-foreground tabular-nums",
                        item.value === "breached" && count > 0 && "bg-destructive/10 font-semibold text-destructive",
                      )}
                    >
                      {count}
                      <span className="sr-only"> tickets</span>
                    </span>
                  ) : null}
                </TabsTrigger>
              );
            })}
          </TabsList>
        </div>
        <FilterBar label="Filter tickets" active={filtered} onClear={clearFilters} className="mb-0">
          <FilterSelect
            label="Request type"
            allLabel="All types"
            value={requestType || null}
            onValueChange={(value) => setParam({ request_type_id: value ?? "" })}
            options={types.map((type) => ({ value: type.id, label: `${type.name}${type.is_active ? "" : " (inactive)"}` }))}
          />
          <NativeSelect
            aria-label="Client"
            size="sm"
            wrapperClassName="w-44"
            className={cn(clientId && "border-primary")}
            value={clientId}
            onChange={(e) => setParam({ client_id: e.target.value })}
          >
            <option value="">All clients</option>
            <option value={NO_CLIENT}>No client</option>
            {clientChoices.map((client) => (
              <option key={client.id} value={client.id}>
                {client.name}
              </option>
            ))}
          </NativeSelect>
          <FilterSelect
            label="Level"
            allLabel="All levels"
            className="min-w-32"
            value={level || null}
            onValueChange={(value) => setParam({ level: value ?? "" })}
            options={SUPPORT_LEVELS.map((value) => ({ value, label: value }))}
          />
        </FilterBar>
        <TabsContent value={view} className="flex min-w-0 flex-col gap-4">
          {query.isPending ? (
            <TableSkeleton rows={6} columns={5} />
          ) : query.error ? (
            <ErrorState error={query.error} onRetry={() => void query.refetch()} />
          ) : items.length === 0 ? (
            filtered ? (
              <EmptyState
                compact
                title="No tickets match these filters"
                action={
                  <Button variant="outline" size="sm" onClick={clearFilters}>
                    <XIcon aria-hidden />
                    Clear filters
                  </Button>
                }
              >
                Try another request type, client or level.
              </EmptyState>
            ) : (
              <EmptyState icon={<InboxIcon />} title={EMPTY[view].title}>
                {EMPTY[view].text}
              </EmptyState>
            )
          ) : (
            <>
              <QueueTable items={items} />
              {query.hasNextPage ? (
                <Button variant="outline" className="self-center" disabled={query.isFetchingNextPage} onClick={() => void query.fetchNextPage()}>
                  {query.isFetchingNextPage ? "Loading more…" : "Load more"}
                </Button>
              ) : null}
            </>
          )}
        </TabsContent>
      </Tabs>
    </div>
  );
}

/** Who has the ticket: a small avatar and the name, or "Unassigned" in grey. */
function Agent({ person }: { person: Assignee | null }) {
  if (!person) return <span className="text-muted-foreground">Unassigned</span>;
  return (
    <span className="inline-flex min-w-0 items-center gap-1.5">
      <UserAvatar name={person.display_name} />
      <span className="min-w-0 break-words whitespace-normal">
        {person.display_name}
        {person.is_member === false || person.is_active === false ? <span className="text-muted-foreground"> (no longer a member)</span> : null}
      </span>
    </span>
  );
}

/**
 * One table for every width. On a phone it keeps what the ticket is and its status; the
 * requester, level, assignee and SLA move under the title, so nothing is lost.
 */
function QueueTable({ items }: { items: QueueItem[] }) {
  return (
    <DataTable
      caption="Tickets, most urgent first"
      rows={items}
      rowKey={({ issue }) => issue.id}
      columns={[
        {
          key: "request",
          header: "Request",
          rowHeader: true,
          cell: ({ issue, ticket }) => (
            <div className="flex min-w-0 flex-col gap-1">
              <span className="flex flex-wrap items-center gap-1.5 font-mono text-xs text-muted-foreground">
                <PriorityIcon priority={issue.priority} />
                {issue.key}
                <LevelBadge level={ticket.level} className="font-sans md:hidden" />
              </span>
              <IssueLink issueKey={issue.key} className="font-medium break-words">
                {issue.title}
              </IssueLink>
              <span className="text-xs text-muted-foreground">
                {ticket.request_type ? ticket.request_type.name : "No request type"} · raised {relativeTime(ticket.created_at)}
              </span>
              <span className="text-xs text-muted-foreground md:hidden">
                {ticket.requester.display_name} · {clientName(ticket.client)}
              </span>
              <span className="flex flex-wrap items-center gap-1.5 md:hidden">
                {issue.status.category !== "done" ? <WaitingOnBadge waitingOn={ticket.waiting_on} audience="agent" /> : null}
                <SlaBadge name="first_response" target={ticket.first_response} />
                <SlaBadge name="resolution" target={ticket.resolution} />
              </span>
              <span className="text-sm lg:hidden">
                <Agent person={issue.assignee} />
              </span>
            </div>
          ),
        },
        {
          key: "requester",
          header: "Requester and client",
          hideBelow: "md",
          className: "whitespace-normal",
          cell: ({ ticket }) => (
            <>
              {ticket.requester.display_name}
              <div className="text-xs text-muted-foreground">{clientName(ticket.client)}</div>
            </>
          ),
        },
        { key: "level", header: "Level", hideBelow: "md", cell: ({ ticket }) => <LevelBadge level={ticket.level} /> },
        { key: "assignee", header: "Assignee", hideBelow: "lg", cell: ({ issue }) => <Agent person={issue.assignee} /> },
        {
          key: "status",
          header: "Status",
          cell: ({ issue, ticket }) => (
            <div className="flex flex-col items-start gap-1">
              <StatusBadge status={issue.status} />
              {issue.status.category !== "done" ? <WaitingOnBadge waitingOn={ticket.waiting_on} audience="agent" className="max-md:hidden" /> : null}
            </div>
          ),
        },
        {
          key: "sla",
          header: "SLA",
          hideBelow: "md",
          cell: ({ ticket }) => (
            <div className="flex flex-col items-start gap-1">
              <SlaBadge name="first_response" target={ticket.first_response} />
              <SlaBadge name="resolution" target={ticket.resolution} />
            </div>
          ),
        },
      ]}
    />
  );
}
