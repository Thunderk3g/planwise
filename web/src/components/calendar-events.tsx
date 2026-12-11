"use client";

/** F-03: events and reminders everyone in a project sees on its calendar. */
import { useMutation, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";

import { Alert } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { Modal } from "@/components/modal";
import { Input } from "@/components/ui/input";
import { Textarea } from "@/components/ui/textarea";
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
  const reminder = entry.kind === "reminder";
  return (
    <li className="min-w-0">
      <button
        type="button"
        onClick={onOpen}
        title={`${reminder ? "Reminder" : "Event"} · ${timeRange(entry)} · ${entry.title}${entry.note ? `\n${entry.note}` : ""}`}
        className={cn(
          "flex w-full min-w-0 items-center gap-1 rounded-md border-l-[3px] px-1.5 py-0.5 text-left text-xs font-medium",
          reminder
            ? "border-amber-500 bg-amber-50 text-amber-950 hover:bg-amber-100 dark:bg-amber-950/60 dark:text-amber-100 dark:hover:bg-amber-950"
            : "border-primary bg-primary/10 text-foreground hover:bg-primary/20",
        )}
      >
        <span className="sr-only">{reminder ? "Reminder: " : "Event: "}</span>
        {reminder ? <BellGlyph /> : null}
        {entry.at_time ? <span className="shrink-0 tabular-nums opacity-80">{entry.at_time}</span> : null}
        <span className="truncate">
          {entry.title}
          {showProject ? <span className="font-normal opacity-70"> · {entry.project.key}</span> : null}
        </span>
      </button>
    </li>
  );
}

function BellGlyph() {
  return (
    <svg viewBox="0 0 16 16" className="size-3 shrink-0" aria-hidden fill="none" stroke="currentColor" strokeWidth="1.6" strokeLinecap="round" strokeLinejoin="round">
      <path d="M4 11.5h8l-1-1.5V7a3 3 0 0 0-6 0v3z" />
      <path d="M6.8 13.5a1.3 1.3 0 0 0 2.4 0" />
    </svg>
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
      <Modal open onClose={onClose} title={title}>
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
      </Modal>
    );
  }

  return (
    <Modal open onClose={onClose} title={title} description="Only the project's members see it on the calendar.">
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
        {error ? <Alert variant="destructive">{error.message}</Alert> : null}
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
    </Modal>
  );
}
