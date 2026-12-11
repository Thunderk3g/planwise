import { Badge } from "@/components/ui/badge";
import type { Meeting } from "@/lib/types";

/** What the worker is doing, in the order it happens. */
export const STAGE_LABEL: Record<string, string> = {
  audio: "Preparing the sound",
  transcribing: "Writing down what was said",
  correcting: "Correcting the text",
  writing: "Writing the minutes and proposing tasks",
};

export function MeetingStatusBadge({ meeting }: { meeting: Pick<Meeting, "status" | "progress"> }) {
  switch (meeting.status) {
    case "ready":
      return <Badge variant="done">Ready</Badge>;
    case "failed":
      return <Badge variant="destructive">Failed</Badge>;
    case "processing":
      return <Badge variant="in_progress">Working {meeting.progress}%</Badge>;
    case "queued":
      return <Badge variant="in_progress">Waiting</Badge>;
    default:
      return <Badge variant="warning">Not finished</Badge>;
  }
}
