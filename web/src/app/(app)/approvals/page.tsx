"use client";

/** Time waiting for a decision in the projects the signed-in person administers. */
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { CheckCheckIcon, CheckIcon, ClockIcon, XIcon } from "lucide-react";
import { useState } from "react";

import { useConfirm } from "@/components/confirm-dialog";
import { DataTable } from "@/components/data-table";
import { IssueLink } from "@/components/issue/bits";
import { EmptyState, ErrorState, PageHeader } from "@/components/page";
import { Alert } from "@/components/ui/alert";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Tabs, TabsContent, TabsList, TabsTrigger } from "@/components/ui/tabs";
import { UserAvatar } from "@/components/user-avatar";
import { ApiError, apiGet, apiPost, errorText, sleep } from "@/lib/api";
import { CAPS, cutNote } from "@/lib/caps";
import { formatDueDate } from "@/lib/format";
import { notify } from "@/lib/notify";
import type { TimeLog } from "@/lib/types";

type State = TimeLog["approval"];
const STATES: { id: State; label: string }[] = [
  { id: "pending", label: "Waiting" },
  { id: "approved", label: "Approved" },
  { id: "rejected", label: "Rejected" },
];

export default function ApprovalsPage() {
  const queryClient = useQueryClient();
  const confirm = useConfirm();
  const [state, setState] = useState<State>("pending");
  const logs = useQuery({
    queryKey: ["approvals", state],
    queryFn: () => apiGet<{ items: TimeLog[]; total_hours: number }>(`/approvals?state=${state}`),
  });
  const decide = useMutation({
    mutationFn: ({ log, approve }: { log: TimeLog; approve: boolean }) =>
      apiPost(`/projects/${log.issue!.project.key}/time-logs/${log.id}/${approve ? "approve" : "reject"}`),
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: ["approvals"] });
      void queryClient.invalidateQueries({ queryKey: ["home"] });
      void queryClient.invalidateQueries({ queryKey: ["timesheet"] });
    },
  });
  const [progress, setProgress] = useState<{ done: number; total: number } | null>(null);
  // One request per entry, so a long list can run into the limit on changes per minute and
  // single entries can be refused. Neither may leave the list half done without saying so:
  // wait when the server asks for it, carry on past an entry that fails, and report the count.
  const approveAll = useMutation({
    mutationFn: async (items: TimeLog[]) => {
      const approve = (log: TimeLog) => apiPost(`/projects/${log.issue!.project.key}/time-logs/${log.id}/approve`);
      const failures: unknown[] = [];
      let done = 0;
      setProgress({ done, total: items.length });
      for (const log of items) {
        try {
          try {
            await approve(log);
          } catch (problem) {
            if (!(problem instanceof ApiError) || problem.status !== 429) throw problem;
            await sleep((problem.retryAfter ?? 30) * 1000 + 250);
            await approve(log);
          }
          done += 1;
          setProgress({ done, total: items.length });
        } catch (problem) {
          // Signed out or offline: nothing after this would go through either.
          if (problem instanceof ApiError && (problem.status === 401 || problem.status === 0)) {
            failures.push(problem);
            break;
          }
          failures.push(problem);
        }
      }
      if (failures.length) {
        throw new ApiError(
          "partly_done",
          `Approved ${done} of ${items.length} entries. The rest were not approved: ${errorText(failures[0])}`,
          0,
          null,
        );
      }
    },
    onSettled: () => {
      setProgress(null);
      void queryClient.invalidateQueries({ queryKey: ["approvals"] });
      void queryClient.invalidateQueries({ queryKey: ["home"] });
      void queryClient.invalidateQueries({ queryKey: ["timesheet"] });
    },
  });
  const error = decide.error ?? approveAll.error;
  const cut = cutNote(logs.data?.items.length ?? 0, CAPS.approvals, "entries", "Older ones appear once these are decided.");

  const items = logs.data?.items ?? [];
  const when = (log: TimeLog) => (
    <>
      {formatDueDate(log.log_date)}
      {log.start_time ? (
        <span className="block text-xs tabular-nums text-muted-foreground">
          {log.end_time ? `${log.start_time}–${log.end_time}` : `from ${log.start_time}`}
        </span>
      ) : null}
    </>
  );

  return (
    <>
      <PageHeader
        title="Approvals"
        description="Time logged in the projects you administer. Approved time can no longer be changed by the person who logged it."
        actions={
          state === "pending" && items.length ? (
            <Button
              disabled={approveAll.isPending}
              onClick={async () => {
                const ok = await confirm({
                  title: items.length === 1 ? "Approve this entry?" : `Approve all ${items.length} entries?`,
                  description: `${logs.data?.total_hours ?? 0} h in total. Approved time can no longer be changed by the person who logged it.`,
                  confirmLabel: "Approve all",
                });
                if (ok) approveAll.mutate(items, { onSuccess: () => notify.success(items.length === 1 ? "1 entry approved." : `${items.length} entries approved.`) });
              }}
            >
              <CheckCheckIcon aria-hidden />
              {approveAll.isPending ? (progress ? `Approving ${progress.done} of ${progress.total}…` : "Approving…") : "Approve all"}
            </Button>
          ) : null
        }
      />
      <Tabs value={state} onValueChange={(value) => setState(value as State)} className="gap-4">
        <TabsList variant="line" aria-label="Which time entries to show" className="w-full justify-start border-b">
          {STATES.map((item) => (
            <TabsTrigger key={item.id} value={item.id} className="flex-none px-3">
              {item.label}
            </TabsTrigger>
          ))}
        </TabsList>
        <TabsContent value={state} className="flex min-w-0 flex-col gap-3">
          {items.length ? (
            <p className="text-sm text-muted-foreground">
              {items.length} {items.length === 1 ? "entry" : "entries"} · <strong className="font-semibold text-foreground tabular-nums">{logs.data?.total_hours} h</strong>
            </p>
          ) : null}
          {error ? <Alert variant="destructive">{errorText(error)}</Alert> : null}
          {cut ? <Alert variant="warning">{cut}</Alert> : null}
          {logs.error ? (
            <ErrorState error={logs.error} onRetry={() => void logs.refetch()} />
          ) : (
            <DataTable
              caption="Time entries: who logged them, on which task, on which day, how many hours, and their note"
              loading={logs.isPending}
              columns={[
                {
                  key: "person",
                  header: "Person",
                  hideBelow: "md",
                  sortValue: (log) => log.user.display_name,
                  cell: (log) => (
                    <span className="flex items-center gap-2">
                      <UserAvatar name={log.user.display_name} />
                      {log.user.display_name}
                    </span>
                  ),
                },
                {
                  key: "task",
                  header: "Task",
                  rowHeader: true,
                  cell: (log) => (
                    <div className="flex min-w-0 flex-col gap-0.5">
                      {/* On a phone the person and the day move in here. */}
                      <span className="flex items-center gap-1.5 text-xs text-muted-foreground md:hidden">
                        <UserAvatar name={log.user.display_name} />
                        <span className="font-medium text-foreground">{log.user.display_name}</span>
                      </span>
                      <span className="break-words">
                        <IssueLink issueKey={log.issue!.key} className="font-mono text-xs text-muted-foreground" />{" "}
                        <IssueLink issueKey={log.issue!.key}>{log.issue!.title}</IssueLink>
                      </span>
                      <span className="text-xs text-muted-foreground">{log.issue!.project.name}</span>
                      <span className="text-xs text-muted-foreground md:hidden">{when(log)}</span>
                      {log.is_billable ? null : <Badge className="md:hidden">Not billable</Badge>}
                      {log.note ? <span className="text-xs break-words text-muted-foreground lg:hidden">“{log.note}”</span> : null}
                    </div>
                  ),
                },
                { key: "day", header: "Day", hideBelow: "md", sortValue: (log) => log.log_date, cell: when },
                {
                  key: "hours",
                  header: "Hours",
                  align: "right",
                  className: "max-sm:px-1.5",
                  sortValue: (log) => log.hours,
                  cell: (log) => (
                    <span className="inline-flex flex-col items-end gap-0.5">
                      <span>
                        {log.hours}
                        <span className="md:hidden"> h</span>
                      </span>
                      {log.is_billable ? null : <Badge className="max-md:hidden">Not billable</Badge>}
                    </span>
                  ),
                },
                {
                  key: "note",
                  header: "Note",
                  hideBelow: "lg",
                  className: "max-w-xs whitespace-normal break-words text-muted-foreground",
                  cell: (log) => log.note,
                },
                {
                  key: "decision",
                  header: "Decision",
                  align: "right",
                  className: "w-px max-sm:px-1.5",
                  cell: (log) => (
                    <span className="flex justify-end gap-1">
                      {log.approval !== "approved" ? (
                        <Button
                          size="sm"
                          variant="outline"
                          disabled={decide.isPending}
                          aria-label={`Approve ${log.hours} h from ${log.user.display_name} on ${log.issue!.key}`}
                          title="Approve"
                          onClick={() => decide.mutate({ log, approve: true }, { onSuccess: () => notify.success("Time approved.", { id: "approval" }) })}
                        >
                          <CheckIcon aria-hidden />
                          <span className="max-sm:sr-only">Approve</span>
                        </Button>
                      ) : null}
                      {log.approval !== "rejected" ? (
                        <Button
                          size="sm"
                          variant="ghost"
                          disabled={decide.isPending}
                          aria-label={`Reject ${log.hours} h from ${log.user.display_name} on ${log.issue!.key}`}
                          title="Reject"
                          onClick={() => decide.mutate({ log, approve: false }, { onSuccess: () => notify.success("Time rejected.", { id: "approval" }) })}
                        >
                          <XIcon aria-hidden />
                          <span className="max-sm:sr-only">Reject</span>
                        </Button>
                      ) : null}
                    </span>
                  ),
                },
              ]}
              rows={items}
              rowKey={(log) => log.id}
              empty={
                <EmptyState icon={<ClockIcon />} title={state === "pending" ? "Nothing is waiting for you" : state === "approved" ? "No approved time yet" : "No rejected time"}>
                  Time appears here when someone logs hours in a project where you are a project admin.
                </EmptyState>
              }
            />
          )}
        </TabsContent>
      </Tabs>
    </>
  );
}
