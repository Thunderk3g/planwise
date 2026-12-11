"use client";

/** Meetings: recordings turned into minutes and proposed tasks (optional feature). */
import { useQuery } from "@tanstack/react-query";
import Link from "next/link";
import { useState } from "react";

import { MeetingStatusBadge } from "@/components/meetings/bits";
import { NewMeetingDialog } from "@/components/meetings/new-meeting";
import { EmptyState, ErrorState, Loading } from "@/components/page";
import { useProject } from "@/components/project/context";
import { useMe } from "@/components/session";
import { Alert } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { ApiError, apiGet } from "@/lib/api";
import { CAPS, cutNote } from "@/lib/caps";
import { formatDueDate } from "@/lib/format";
import { clock } from "@/lib/meeting-upload";
import type { MeetingList } from "@/lib/types";

export default function MeetingsPage() {
  const { project, canWrite } = useProject();
  const me = useMe();
  const [adding, setAdding] = useState<"record" | "upload" | null>(null);
  const query = useQuery({
    queryKey: ["project", project.key, "meetings"],
    queryFn: () => apiGet<MeetingList>(`/projects/${project.key}/meetings`),
    // Keep the list fresh while something is being worked on.
    refetchInterval: (q) => (q.state.data?.meetings.some((m) => m.status === "queued" || m.status === "processing") ? 5000 : false),
  });

  if (query.isPending) return <Loading />;
  if (query.error) {
    if (query.error instanceof ApiError && query.error.status === 403) {
      return <Alert tone="info">Meetings is open to the people a Planwise admin has allowed to use Meetings and AI. Ask an admin if you need it.</Alert>;
    }
    return <ErrorState error={query.error} />;
  }
  const list = query.data;
  const canAdd = canWrite && list.ready;
  const cut = cutNote(list.meetings.length, CAPS.meetings, "meetings");

  return (
    <div className="flex flex-col gap-3">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <p className="max-w-2xl text-sm text-muted-foreground">
          Record a meeting or upload a recording. Planwise writes the minutes and proposes tasks; nothing becomes a
          task until someone here accepts it.
        </p>
        <span className="flex gap-2">
          <Button variant="outline" disabled={!canAdd} onClick={() => setAdding("upload")}>
            Upload recording
          </Button>
          <Button disabled={!canAdd} onClick={() => setAdding("record")}>
            Record meeting
          </Button>
        </span>
      </div>

      {!list.ready ? (
        <Alert tone="info">
          Recording is not set up on this server yet.{" "}
          {me.user.is_admin ? (
            <>
              Add the speech-to-text and AI keys under{" "}
              <Link href="/admin/ai" className="font-medium text-primary hover:underline">
                Admin, Meetings and AI
              </Link>
              .
            </>
          ) : (
            "A Planwise admin adds the speech-to-text and AI keys under Admin, Meetings and AI."
          )}
        </Alert>
      ) : null}

      {cut ? <Alert tone="warn">{cut}</Alert> : null}
      {list.meetings.length === 0 ? (
        <EmptyState title="No meetings yet">
          Record the next project meeting here. When it ends, the minutes and a list of proposed tasks are ready in a few
          minutes.
        </EmptyState>
      ) : (
        <div className="overflow-x-auto rounded-lg border bg-card">
          <table className="w-full text-left text-sm">
            <thead className="bg-muted/50 text-muted-foreground">
              <tr>
                <th scope="col" className="px-3 py-2 font-medium">Meeting</th>
                <th scope="col" className="px-3 py-2 font-medium">Date</th>
                <th scope="col" className="px-3 py-2 font-medium">Length</th>
                <th scope="col" className="px-3 py-2 font-medium">Status</th>
                <th scope="col" className="px-3 py-2 font-medium">Tasks to review</th>
                <th scope="col" className="px-3 py-2 font-medium">Added by</th>
              </tr>
            </thead>
            <tbody>
              {list.meetings.map((meeting) => (
                <tr key={meeting.id} className="border-t align-top hover:bg-accent/50">
                  <td className="max-w-md px-3 py-2">
                    <Link href={`/p/${project.key}/meetings/${meeting.id}`} className="font-medium text-primary hover:underline">
                      {meeting.title}
                    </Link>
                    {meeting.summary ? <p className="line-clamp-2 text-muted-foreground">{meeting.summary}</p> : null}
                  </td>
                  <td className="px-3 py-2 whitespace-nowrap">{formatDueDate(meeting.held_on)}</td>
                  <td className="px-3 py-2 tabular-nums whitespace-nowrap text-muted-foreground">
                    {meeting.duration_seconds ? clock(meeting.duration_seconds) : ""}
                  </td>
                  <td className="px-3 py-2">
                    <MeetingStatusBadge meeting={meeting} />
                  </td>
                  <td className="px-3 py-2 tabular-nums">{meeting.status === "ready" ? meeting.open_proposals || "None" : ""}</td>
                  <td className="px-3 py-2 whitespace-nowrap">{meeting.created_by?.display_name ?? ""}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}

      {adding ? <NewMeetingDialog kind={adding} projectKey={project.key} list={list} onClose={() => setAdding(null)} /> : null}
    </div>
  );
}
