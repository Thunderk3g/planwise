"use client";

/** F-03: events and reminders everyone in a project sees on its calendar. */
import { useMutation, useQueryClient } from "@tanstack/react-query";
import { BellIcon, CalendarDaysIcon, Trash2Icon } from "lucide-react";
import { useState } from "react";

import { useConfirm } from "@/components/confirm-dialog";
import { ChoiceCards, Field, FormActions } from "@/components/form";
import { Modal } from "@/components/modal";
import { Alert } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Textarea } from "@/components/ui/textarea";
import { apiDelete, apiPatch, apiPost, errorText } from "@/lib/api";
import { formatDueDate } from "@/lib/format";
import { notify } from "@/lib/notify";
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
          "flex w-full min-w-0 items-center gap-1 rounded-md border-l-[3px] px-1.5 py-0.5 text-left text-xs font-medium text-foreground outline-none focus-visible:ring-[3px] focus-visible:ring-ring/50",
          reminder ? "border-warning bg-warning/15 hover:bg-warning/25" : "border-primary bg-primary/10 hover:bg-primary/20",
        )}
      >
        <span className="sr-only">{reminder ? "Reminder: " : "Event: "}</span>
        {reminder ? <BellIcon aria-hidden className="size-3 shrink-0" /> : null}
        {entry.at_time ? <span className="shrink-0 tabular-nums opacity-80">{entry.at_time}</span> : null}
        <span className="truncate">
          {entry.title}
          {showProject ? <span className="font-normal opacity-70"> · {entry.project.key}</span> : null}
        </span>
      </button>
    </li>
  );
}

const KIND_NAME = { event: "Event", reminder: "Reminder" } as const;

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
  const confirm = useConfirm();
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
    onSuccess: (saved) => {
      done();
      notify.success(`${KIND_NAME[saved.kind] ?? "Entry"} ${entry ? "saved" : "added"}.`);
    },
  });
  const remove = useMutation({
    mutationFn: () => apiDelete(`/projects/${project}/events/${entry!.id}`),
    onSuccess: () => {
      done();
      notify.success(`${KIND_NAME[entry!.kind]} deleted.`);
    },
  });
  const error = save.error ?? remove.error;
  const title = entry ? (editable ? `Edit ${entry.kind}` : entry.title) : "Add to the calendar";

  if (entry && !editable) {
    const KindIcon = entry.kind === "reminder" ? BellIcon : CalendarDaysIcon;
    return (
      <Modal open onClose={onClose} title={title} size="sm">
        <div className="flex flex-col gap-3 text-sm">
          <p className="flex items-start gap-2">
            <KindIcon aria-hidden className="mt-0.5 size-4 shrink-0 text-muted-foreground" />
            <span>
              {KIND_NAME[entry.kind]} · {formatDueDate(entry.on_date)}, {timeRange(entry).toLowerCase()} · {entry.project.name}
            </span>
          </p>
          {entry.note ? <p className="break-words whitespace-pre-wrap">{entry.note}</p> : null}
          <p className="text-muted-foreground">
            Added by {entry.created_by?.display_name ?? "someone no longer here"}. Only that person or a project admin can change it.
          </p>
          <FormActions>
            <Button variant="outline" onClick={onClose}>
              Close
            </Button>
          </FormActions>
        </div>
      </Modal>
    );
  }

  return (
    <Modal open onClose={onClose} title={title} description="Only the project's members see it on the calendar.">
      <form
        className="flex flex-col gap-4"
        onSubmit={(event) => {
          event.preventDefault();
          save.mutate();
        }}
      >
        <ChoiceCards
          label="Kind"
          value={form.kind}
          onValueChange={(kind) => set({ kind: kind as Form["kind"] })}
          className="grid-cols-2 sm:grid-cols-2"
          options={[
            { value: "event", label: "Event", description: "Shows on the calendar." },
            { value: "reminder", label: "Reminder", description: "Also notifies everyone." },
          ]}
        />
        <Field label="Title">
          {(props) => <Input {...props} required maxLength={400} value={form.title} onChange={(e) => set({ title: e.target.value })} />}
        </Field>
        <div className="grid grid-cols-2 gap-4 sm:grid-cols-3">
          <Field label="Date" className="col-span-2 sm:col-span-1">
            {(props) => <Input {...props} type="date" required value={form.on_date} onChange={(e) => set({ on_date: e.target.value })} />}
          </Field>
          <Field label="Starts" hint="Leave empty for all day.">
            {(props) => <Input {...props} type="time" value={form.at_time} onChange={(e) => set({ at_time: e.target.value })} />}
          </Field>
          <Field label="Ends" optional error={badRange ? "The end time must be after the start time." : null}>
            {(props) => (
              <Input
                {...props}
                type="time"
                disabled={!form.at_time}
                value={form.at_time ? form.end_time : ""}
                onChange={(e) => set({ end_time: e.target.value })}
              />
            )}
          </Field>
        </div>
        <Field label="Note" optional>
          {(props) => <Textarea {...props} maxLength={4000} value={form.note} onChange={(e) => set({ note: e.target.value })} />}
        </Field>
        {form.kind === "reminder" ? (
          <p className="text-sm text-muted-foreground">
            Everyone in the project gets a note in the bell {form.at_time ? `at ${form.at_time}` : "at 09:00"} on the day
            {entry?.reminded ? " (this one has already gone out; change the date or time to send it again)" : ""}.
          </p>
        ) : null}
        {error ? <Alert variant="destructive">{errorText(error)}</Alert> : null}
        <FormActions
          start={
            entry ? (
              <Button
                variant="ghost"
                className="text-destructive hover:text-destructive"
                disabled={remove.isPending}
                onClick={async () => {
                  const ok = await confirm({
                    title: `Delete “${entry.title}”?`,
                    description: `The ${entry.kind} is removed from the calendar for everyone in the project. This cannot be undone.`,
                    confirmLabel: "Delete",
                    destructive: true,
                  });
                  if (ok) remove.mutate();
                }}
              >
                <Trash2Icon aria-hidden />
                {remove.isPending ? "Deleting…" : "Delete"}
              </Button>
            ) : null
          }
        >
          <Button variant="ghost" onClick={onClose}>
            Cancel
          </Button>
          <Button type="submit" disabled={save.isPending || badRange || !form.title.trim() || !form.on_date}>
            {save.isPending ? "Saving…" : entry ? "Save" : "Add"}
          </Button>
        </FormActions>
      </form>
    </Modal>
  );
}
