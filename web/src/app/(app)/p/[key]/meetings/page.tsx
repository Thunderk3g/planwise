"use client";

/** Meetings: recordings turned into minutes and proposed tasks (optional feature). */
import { useQuery } from "@tanstack/react-query";
import { MicIcon, UploadIcon } from "lucide-react";
import Link from "next/link";
import { useState } from "react";

import { DataTable } from "@/components/data-table";
import { MeetingStatusBadge } from "@/components/meetings/bits";
import { NewMeetingDialog } from "@/components/meetings/new-meeting";
import { EmptyState, ErrorState, PageIntro, TableSkeleton } from "@/components/page";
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
    // The tab is hidden from people without Meetings and AI; an address typed by hand gets the note below, not a refused request.
    enabled: me.ai.access,
    // Keep the list fresh while something is being worked on.
    refetchInterval: (q) => (q.state.data?.meetings.some((m) => m.status === "queued" || m.status === "processing") ? 5000 : false),
  });

  const notAllowed = <Alert variant="info">Meetings is open to the people a Planwise admin has allowed to use Meetings and AI. Ask an admin if you need it.</Alert>;
  if (!me.ai.access) return notAllowed;
  if (query.isPending) return <TableSkeleton rows={4} columns={5} />;
  if (query.error) {
    if (query.error instanceof ApiError && query.error.status === 403) return notAllowed;
    return <ErrorState error={query.error} onRetry={() => void query.refetch()} />;
  }
  const list = query.data;
  const canAdd = canWrite && list.ready;
  const record = (
    <Button disabled={!canAdd} onClick={() => setAdding("record")}>
      <MicIcon aria-hidden />
      Record meeting
    </Button>
  );
  const cut = cutNote(list.meetings.length, CAPS.meetings, "meetings");

  return (
    <div className="flex min-w-0 flex-col gap-4">
      <PageIntro
        actions={
          <>
            <Button variant="outline" disabled={!canAdd} onClick={() => setAdding("upload")}>
              <UploadIcon aria-hidden />
              Upload recording
            </Button>
            {record}
          </>
        }
      >
        Record a meeting or upload a recording. Planwise writes the minutes and proposes tasks; nothing becomes a
        task until someone here accepts it.
      </PageIntro>

      {!list.ready ? (
        <Alert variant="info">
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

      {cut ? <Alert variant="warning">{cut}</Alert> : null}
      <DataTable
        caption="Meetings of this project, with their date, length, status and the number of proposed tasks still to review"
        columns={[
          {
            key: "meeting",
            header: "Meeting",
            rowHeader: true,
            sortValue: (meeting) => meeting.title,
            className: "max-w-md",
            cell: (meeting) => (
              <div className="flex min-w-0 flex-col gap-0.5">
                <Link href={`/p/${project.key}/meetings/${meeting.id}`} className="font-medium break-words text-primary hover:underline">
                  {meeting.title}
                </Link>
                {meeting.summary ? <p className="line-clamp-2 text-muted-foreground">{meeting.summary}</p> : null}
                {/* The columns a phone has no room for, as one more line. */}
                <span className="text-xs text-muted-foreground md:hidden">
                  {formatDueDate(meeting.held_on)}
                  {meeting.duration_seconds ? ` · ${clock(meeting.duration_seconds)}` : ""}
                  {meeting.status === "ready" && meeting.open_proposals ? ` · ${meeting.open_proposals} to review` : ""}
                </span>
              </div>
            ),
          },
          { key: "date", header: "Date", hideBelow: "md", sortValue: (meeting) => meeting.held_on, cell: (meeting) => formatDueDate(meeting.held_on) },
          {
            key: "length",
            header: "Length",
            align: "right",
            hideBelow: "md",
            className: "text-muted-foreground",
            cell: (meeting) => (meeting.duration_seconds ? clock(meeting.duration_seconds) : ""),
          },
          { key: "status", header: "Status", cell: (meeting) => <MeetingStatusBadge meeting={meeting} /> },
          {
            key: "proposals",
            header: "Tasks to review",
            align: "right",
            hideBelow: "md",
            cell: (meeting) => (meeting.status === "ready" ? meeting.open_proposals || <span className="text-muted-foreground">None</span> : ""),
          },
          { key: "by", header: "Added by", hideBelow: "lg", cell: (meeting) => meeting.created_by?.display_name ?? "" },
        ]}
        rows={list.meetings}
        rowKey={(meeting) => meeting.id}
        empty={
          <EmptyState icon={<MicIcon />} title="No meetings yet" action={canAdd ? record : null}>
            Record the next project meeting here. When it ends, the minutes and a list of proposed tasks are ready in a few
            minutes.
          </EmptyState>
        }
      />

      {adding ? <NewMeetingDialog kind={adding} projectKey={project.key} list={list} onClose={() => setAdding(null)} /> : null}
    </div>
  );
}
