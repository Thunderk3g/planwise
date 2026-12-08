"use client";

/** F-03: events and reminders everyone in a project sees on its calendar. */
import { useMutation, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";

import { Alert } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { Dialog } from "@/components/ui/dialog";
import { Input, Textarea } from "@/components/ui/input";
import { apiDelete, apiPatch, apiPost } from "@/lib/api";
import { formatDueDate } from "@/lib/format";
import { cn } from "@/lib/utils";

export type CalendarEntry = {
  id: string;
  kind: "event" | "reminder";
  title: string;
  on_date: string;
  at_time: string | null;
  end_time: string | null;
  note: string;
  remind_at: string | null;
  reminded: boolean;
  project: { key: string; name: string };
  created_by: { id: string; display_name: string } | null;
  can_edit: boolean;
};

export function timeRange(entry: Pick<CalendarEntry, "at_time" | "end_time">): string {
  if (!entry.at_time) return "All day";
  return entry.end_time ? `${entry.at_time}–${entry.end_time}` : entry.at_time;
}

export function EntryChip({ entry, showProject, onOpen }: { entry: CalendarEntry; showProject: boolean; onOpen: () => void }) {
  return (
    <li>
      <button
        type="button"
        onClick={onOpen}
        title={`${timeRange(entry)} · ${entry.title}${entry.note ? `\n${entry.note}` : ""}`}
        className={cn(
          "w-full truncate rounded px-1 py-0.5 text-left text-xs font-medium",
          entry.kind === "reminder"
            ? "bg-amber-100 text-amber-900 hover:bg-amber-200 dark:bg-amber-950 dark:text-amber-100"
            : "bg-primary/15 text-foreground hover:bg-primary/25",
        )}
      >
        <span aria-hidden>{entry.kind === "reminder" ? "⏰" : "📅"}</span>{" "}
        <span className="sr-only">{entry.kind === "reminder" ? "Reminder: " : "Event: "}</span>
        {entry.at_time ? <span className="tabular-nums">{entry.at_time} </span> : null}
        {entry.title}
        {showProject ? <span className="font-normal text-muted-foreground"> · {entry.project.key}</span> : null}
      </button>
    </li>
  );
}

type Form = { kind: "event" | "reminder"; title: string; on_date: string; at_time: string; end_time: string; note: string };

/** Add (no `entry`) or see, change and delete one entry. */
export function EntryDialog({
  project,
  entry,
  day,
  onClose,
}: {
  project: string;
  entry?: CalendarEntry;
  day?: string;
  onClose: () => void;
}) {
  const client = useQueryClient();
  const editable = !entry || entry.can_edit;
  const [form, setForm] = useState<Form>({
    kind: entry?.kind ?? "event",
    title: entry?.title ?? "",
    on_date: entry?.on_date ?? day ?? "",
    at_time: entry?.at_time ?? "",
    end_time: entry?.end_time ?? "",
    note: entry?.note ?? "",
  });
  const set = (change: Partial<Form>) => setForm((current) => ({ ...current, ...change }));
  const done = () => {
    void client.invalidateQueries({ queryKey: ["calendar-events"] });
    onClose();
  };
  const body = { ...form, at_time: form.at_time || null, end_time: (form.at_time && form.end_time) || null };
  const badRange = Boolean(form.at_time && form.end_time && form.end_time <= form.at_time);
  const save = useMutation({
    mutationFn: () =>
      entry
        ? apiPatch<CalendarEntry>(`/projects/${project}/events/${entry.id}`, body)
        : apiPost<CalendarEntry>(`/projects/${project}/events`, body),
    onSuccess: done,
  });
  const remove = useMutation({
    mutationFn: () => apiDelete(`/projects/${project}/events/${entry!.id}`),
    onSuccess: done,
  });
  const error = save.error ?? remove.error;
  const title = entry ? (editable ? `Edit ${entry.kind}` : entry.title) : "Add to the calendar";

  if (entry && !editable) {
    return (
      <Dialog open onClose={onClose} title={title}>
        <div className="flex flex-col gap-2 text-sm">
          <p>
            {entry.kind === "reminder" ? "⏰ Reminder" : "📅 Event"} · {formatDueDate(entry.on_date)}
            , {timeRange(entry).toLowerCase()} · {entry.project.name}
          </p>
          {entry.note ? <p className="whitespace-pre-wrap">{entry.note}</p> : null}
          <p className="text-muted-foreground">Added by {entry.created_by?.display_name ?? "someone no longer here"}.</p>
          <div className="flex justify-end">
            <Button variant="outline" onClick={onClose}>
              Close
            </Button>
          </div>
        </div>
      </Dialog>
    );
  }

  return (
    <Dialog open onClose={onClose} title={title} description="Only the project's members see it on the calendar.">
      <form
        className="flex flex-col gap-3"
        onSubmit={(event) => {
          event.preventDefault();
          save.mutate();
        }}
      >
        <fieldset className="flex gap-4 text-sm">
          <legend className="sr-only">Kind</legend>
          <label className="flex items-center gap-2">
            <input type="radio" name="kind" checked={form.kind === "event"} onChange={() => set({ kind: "event" })} /> Event
          </label>
          <label className="flex items-center gap-2">
            <input type="radio" name="kind" checked={form.kind === "reminder"} onChange={() => set({ kind: "reminder" })} /> Reminder
          </label>
        </fieldset>
        <label className="flex flex-col gap-1 text-sm font-medium">
          Title
          <Input required maxLength={200} value={form.title} onChange={(e) => set({ title: e.target.value })} />
        </label>
        <div className="flex flex-wrap gap-3">
          <label className="flex flex-col gap-1 text-sm font-medium">
            Date
            <Input type="date" required value={form.on_date} onChange={(e) => set({ on_date: e.target.value })} />
          </label>
          <label className="flex flex-col gap-1 text-sm font-medium">
            Starts <span className="font-normal text-muted-foreground">(empty: all day)</span>
            <Input type="time" value={form.at_time} onChange={(e) => set({ at_time: e.target.value })} />
          </label>
          <label className="flex flex-col gap-1 text-sm font-medium">
            Ends <span className="font-normal text-muted-foreground">(optional)</span>
            <Input
              type="time"
              disabled={!form.at_time}
              value={form.at_time ? form.end_time : ""}
              aria-invalid={badRange || undefined}
              onChange={(e) => set({ end_time: e.target.value })}
            />
          </label>
        </div>
        {badRange ? <p className="text-sm text-danger">The end time must be after the start time.</p> : null}
        <label className="flex flex-col gap-1 text-sm font-medium">
          Note <span className="font-normal text-muted-foreground">(optional)</span>
          <Textarea maxLength={2000} value={form.note} onChange={(e) => set({ note: e.target.value })} />
        </label>
        {form.kind === "reminder" ? (
          <p className="text-sm text-muted-foreground">
            Everyone in the project gets a note in the bell {form.at_time ? `at ${form.at_time}` : "at 09:00"} on the day
            {entry?.reminded ? " (this one has already gone out; change the date or time to send it again)" : ""}.
          </p>
        ) : null}
        {error ? <Alert tone="danger">{error.message}</Alert> : null}
        <div className="flex flex-wrap justify-between gap-2">
          {entry ? (
            <Button
              variant="destructive"
              disabled={remove.isPending}
              onClick={() => {
                if (window.confirm(`Delete “${entry.title}” for everyone?`)) remove.mutate();
              }}
            >
              Delete
            </Button>
          ) : (
            <span />
          )}
          <div className="flex gap-2">
            <Button variant="outline" onClick={onClose}>
              Cancel
            </Button>
            <Button type="submit" disabled={save.isPending || badRange || !form.title.trim() || !form.on_date}>
              {entry ? "Save" : "Add"}
            </Button>
          </div>
        </div>
      </form>
    </Dialog>
  );
}
