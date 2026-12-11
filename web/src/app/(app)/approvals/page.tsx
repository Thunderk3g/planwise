"use client";

/** Time waiting for a decision in the projects the signed-in person administers. */
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";

import { IssueLink } from "@/components/issue/bits";
import { EmptyState, ErrorState, Loading, PageHeader } from "@/components/page";
import { Alert } from "@/components/ui/alert";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { ApiError, apiGet, apiPost, errorText, sleep } from "@/lib/api";
import { CAPS, cutNote } from "@/lib/caps";
import { formatDueDate } from "@/lib/format";
import type { TimeLog } from "@/lib/types";

type State = TimeLog["approval"];
const STATES: { id: State; label: string }[] = [
  { id: "pending", label: "Waiting" },
  { id: "approved", label: "Approved" },
  { id: "rejected", label: "Rejected" },
];

export default function ApprovalsPage() {
  const queryClient = useQueryClient();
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

  return (
    <>
      <PageHeader title="Approvals" description="Time logged in the projects you administer. Approved time can no longer be changed by the person who logged it." />
      <div className="mb-3 flex flex-wrap items-center gap-2">
        <div role="tablist" className="flex gap-1">
          {STATES.map((item) => (
            <Button key={item.id} role="tab" aria-selected={state === item.id} size="sm" variant={state === item.id ? "default" : "outline"} onClick={() => setState(item.id)}>
              {item.label}
            </Button>
          ))}
        </div>
        {logs.data?.items.length ? (
          <span className="ml-auto flex items-center gap-3 text-sm">
            {logs.data.items.length} entries · <strong className="tabular-nums">{logs.data.total_hours} h</strong>
            {state === "pending" ? (
              <Button size="sm" disabled={approveAll.isPending} onClick={() => approveAll.mutate(logs.data.items)}>
                {approveAll.isPending ? (progress ? `Approving ${progress.done} of ${progress.total}…` : "Approving…") : "Approve all"}
              </Button>
            ) : null}
          </span>
        ) : null}
      </div>
      {error ? <Alert tone="danger" className="mb-3">{errorText(error)}</Alert> : null}
      {cut ? <Alert tone="warn" className="mb-3">{cut}</Alert> : null}
      {logs.isPending ? (
        <Loading />
      ) : logs.error ? (
        <ErrorState error={logs.error} />
      ) : logs.data.items.length === 0 ? (
        <EmptyState title={state === "pending" ? "Nothing is waiting for you" : "Nothing here"}>
          Time appears here when someone logs hours in a project where you are a project admin.
        </EmptyState>
      ) : (
        <div className="overflow-x-auto rounded-lg border bg-card">
          <table className="w-full text-left text-sm">
            <thead className="bg-muted/50 text-muted-foreground">
              <tr>
                <th scope="col" className="px-3 py-2 font-medium">Person</th>
                <th scope="col" className="px-3 py-2 font-medium">Task</th>
                <th scope="col" className="px-3 py-2 font-medium">Day</th>
                <th scope="col" className="px-3 py-2 text-right font-medium">Hours</th>
                <th scope="col" className="px-3 py-2 font-medium">Note</th>
                <th scope="col" className="px-3 py-2 font-medium"><span className="sr-only">Decision</span></th>
              </tr>
            </thead>
            <tbody>
              {logs.data.items.map((log) => (
                <tr key={log.id} className="border-t">
                  <td className="px-3 py-2 whitespace-nowrap">{log.user.display_name}</td>
                  <td className="px-3 py-2">
                    <IssueLink issueKey={log.issue!.key} className="font-mono text-xs text-muted-foreground" />{" "}
                    <IssueLink issueKey={log.issue!.key}>{log.issue!.title}</IssueLink>
                    <div className="text-xs text-muted-foreground">{log.issue!.project.name}</div>
                  </td>
                  <td className="px-3 py-2 whitespace-nowrap">
                    {formatDueDate(log.log_date)}
                    {log.start_time ? (
                      <span className="block text-xs tabular-nums text-muted-foreground">
                        {log.end_time ? `${log.start_time}–${log.end_time}` : `from ${log.start_time}`}
                      </span>
                    ) : null}
                  </td>
                  <td className="px-3 py-2 text-right tabular-nums">
                    {log.hours} {log.is_billable ? null : <Badge>Not billable</Badge>}
                  </td>
                  <td className="px-3 py-2 text-muted-foreground">{log.note}</td>
                  <td className="px-3 py-2">
                    <span className="flex justify-end gap-1">
                      {log.approval !== "approved" ? (
                        <Button size="sm" disabled={decide.isPending} onClick={() => decide.mutate({ log, approve: true })}>
                          Approve
                        </Button>
                      ) : null}
                      {log.approval !== "rejected" ? (
                        <Button size="sm" variant="outline" disabled={decide.isPending} onClick={() => decide.mutate({ log, approve: false })}>
                          Reject
                        </Button>
                      ) : null}
                    </span>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </>
  );
}
