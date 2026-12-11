"use client";

import { useMutation, useQueryClient } from "@tanstack/react-query";
import { useState, type ReactNode } from "react";

import { ChoiceSelect } from "@/components/commit-inputs";
import { spanHours } from "@/components/issue/planning-panels";
import { hours } from "@/components/project/planning";
import { SlaBadge, Stars, WaitingOnBadge } from "@/components/tickets/bits";
import { clientOptions, useClients } from "@/components/tickets/client-data";
import { Alert } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { apiPatch, apiPost, errorText } from "@/lib/api";
import { formatDateTime, todayIso } from "@/lib/format";
import { SUPPORT_LEVELS, clientName } from "@/lib/tickets";
import type { Category, SupportLevel, Ticket } from "@/lib/types";

/**
 * On a ticket's issue page: who raised it, its client and level, SLA targets, time spent and how
 * it was rated. Agents who can edit the issue change the client and level here and log time.
 */
export function TicketPanel({
  issueKey,
  projectKey,
  ticket,
  category,
  canWrite,
  onChanged,
  onTimeLogged,
}: {
  issueKey: string;
  projectKey: string;
  ticket: Ticket;
  category: Category;
  canWrite: boolean;
  onChanged: (ticket: Ticket) => void;
  onTimeLogged: () => void;
}) {
  const queryClient = useQueryClient();
  const clients = useClients(canWrite);
  // Client and level are ChoiceSelects: one save for the option the person stops on. A plain
  // select saved every option an arrow key passed, and each save writes history and moves
  // the SLA targets.
  const update = useMutation({
    mutationFn: (changes: { client_id?: string | null; level?: SupportLevel }) =>
      apiPatch<Ticket>(`/issues/${encodeURIComponent(issueKey)}/ticket`, changes),
    onSuccess: (next) => {
      onChanged(next);
      void queryClient.invalidateQueries({ queryKey: ["queue", projectKey] });
      void queryClient.invalidateQueries({ queryKey: ["support"] });
      void queryClient.invalidateQueries({ queryKey: ["history", issueKey] });
    },
  });

  return (
    <section aria-labelledby="ticket-heading" className="flex flex-col gap-3 rounded-lg border border-t-2 border-t-primary bg-card p-4 text-sm">
      <div className="flex flex-wrap items-center justify-between gap-x-2 gap-y-1">
        <h2 id="ticket-heading" className="whitespace-nowrap font-semibold">
          Help desk ticket
        </h2>
        {category !== "done" ? <WaitingOnBadge waitingOn={ticket.waiting_on} audience="agent" /> : null}
      </div>
      <Row label="Requester">
        <span className="font-medium">{ticket.requester.display_name}</span>{" "}
        <a href={`mailto:${ticket.requester.email}`} className="block truncate text-muted-foreground hover:underline">
          {ticket.requester.email}
        </a>
      </Row>
      <Row label="Request type">{ticket.request_type?.name ?? <span className="text-muted-foreground">None</span>}</Row>
      {canWrite ? (
        <>
          <ControlRow label="Client">
            <ChoiceSelect
              className="h-9 py-1"
              value={ticket.client?.id ?? ""}
              disabled={update.isPending || clients.isPending}
              onChoose={(id) => update.mutate({ client_id: id || null })}
            >
              <option value="">No client</option>
              {clientOptions(clients.data, ticket.client).map((c) => (
                <option key={c.id} value={c.id}>
                  {c.name}
                </option>
              ))}
            </ChoiceSelect>
          </ControlRow>
          <ControlRow label="Level">
            <ChoiceSelect
              className="h-9 py-1"
              value={ticket.level}
              disabled={update.isPending}
              onChoose={(level) => update.mutate({ level: level as SupportLevel })}
            >
              {SUPPORT_LEVELS.map((level) => (
                <option key={level} value={level}>
                  {level}
                </option>
              ))}
            </ChoiceSelect>
          </ControlRow>
          {update.error ? <Alert tone="danger">{errorText(update.error)}</Alert> : null}
        </>
      ) : (
        <>
          <Row label="Client">
            {ticket.client ? ticket.client.name : <span className="text-muted-foreground">{clientName(null)}</span>}
          </Row>
          <Row label="Level">{ticket.level}</Row>
        </>
      )}
      <Row label="First response">
        <div className="flex flex-col items-start gap-1">
          <SlaBadge name="first_response" target={ticket.first_response} compact />
          {ticket.first_responded_at ? (
            <span className="text-muted-foreground">Answered {formatDateTime(ticket.first_responded_at)}</span>
          ) : ticket.first_response.due_at ? (
            <span className="text-muted-foreground">Due {formatDateTime(ticket.first_response.due_at)}</span>
          ) : null}
        </div>
      </Row>
      <Row label="Resolution">
        <div className="flex flex-col items-start gap-1">
          <SlaBadge name="resolution" target={ticket.resolution} compact />
          {ticket.resolution.due_at ? <span className="text-muted-foreground">Due {formatDateTime(ticket.resolution.due_at)}</span> : null}
        </div>
      </Row>
      <div className="grid grid-cols-2 gap-3">
        <Row label={category === "done" ? "Time to resolve" : "Open for"}>
          <span className="tabular-nums">{hours(ticket.elapsed_hours)}</span>
        </Row>
        <Row label="Time logged">
          <span className="tabular-nums">{hours(ticket.logged_hours)}</span>
        </Row>
      </div>
      {canWrite ? <QuickTimeLog issueKey={issueKey} onLogged={onTimeLogged} /> : null}
      {ticket.satisfaction !== null ? (
        <Row label="Satisfaction">
          <Stars value={ticket.satisfaction} />
          {ticket.satisfaction_comment ? <p className="mt-1 whitespace-pre-wrap text-muted-foreground">“{ticket.satisfaction_comment}”</p> : null}
        </Row>
      ) : null}
      <p className="text-xs text-muted-foreground">
        Replies reach the requester by notification. Internal notes and logged time stay inside the team.
      </p>
    </section>
  );
}

/** A small form for the existing time-log route; the Time tab below lists and edits every entry. */
function QuickTimeLog({ issueKey, onLogged }: { issueKey: string; onLogged: () => void }) {
  const queryClient = useQueryClient();
  const [form, setForm] = useState({ hours: "", log_date: todayIso(), start_time: "", end_time: "", note: "" });
  const [logged, setLogged] = useState<string | null>(null);
  const span = spanHours(form.start_time, form.end_time);
  const badSpan = Boolean(form.start_time && form.end_time && span <= 0);
  const add = useMutation({
    mutationFn: () =>
      apiPost(`/issues/${encodeURIComponent(issueKey)}/time-logs`, {
        hours: form.hours ? Number(form.hours) : null,
        log_date: form.log_date,
        start_time: form.start_time || null,
        end_time: (form.start_time && form.end_time) || null,
        note: form.note,
        is_billable: true,
      }),
    onSuccess: () => {
      setLogged(`${hours(form.hours ? Number(form.hours) : span)} logged.`);
      setForm({ ...form, hours: "", start_time: "", end_time: "", note: "" });
      void queryClient.invalidateQueries({ queryKey: ["time-logs", issueKey] });
      void queryClient.invalidateQueries({ queryKey: ["timesheet"] });
      void queryClient.invalidateQueries({ queryKey: ["home"] });
      void queryClient.invalidateQueries({ queryKey: ["support"] });
      onLogged();
    },
  });

  return (
    <form
      aria-label="Log time on this ticket"
      className="flex flex-col gap-2 rounded-md border bg-muted/40 p-3"
      onSubmit={(e) => {
        e.preventDefault();
        setLogged(null);
        add.mutate();
      }}
    >
      <span className="text-xs font-medium text-muted-foreground">Log time</span>
      <div className="grid grid-cols-[5rem_minmax(0,1fr)] gap-2">
        <label className="flex flex-col gap-1 text-xs font-medium">
          Hours
          <Input
            type="number"
            min={0.25}
            max={24}
            step={0.25}
            required={!(span > 0)}
            placeholder={span > 0 ? String(span) : undefined}
            className="h-9 px-2"
            value={form.hours}
            onChange={(e) => setForm({ ...form, hours: e.target.value })}
          />
        </label>
        <label className="flex flex-col gap-1 text-xs font-medium">
          Day
          <Input
            type="date"
            max={todayIso()}
            required
            className="h-9 px-2"
            value={form.log_date}
            onChange={(e) => setForm({ ...form, log_date: e.target.value })}
          />
        </label>
      </div>
      <div className="grid grid-cols-2 gap-2">
        <label className="flex flex-col gap-1 text-xs font-medium">
          <span>
            From <span className="font-normal text-muted-foreground">(optional)</span>
          </span>
          <Input type="time" className="h-9 px-2" value={form.start_time} onChange={(e) => setForm({ ...form, start_time: e.target.value })} />
        </label>
        <label className="flex flex-col gap-1 text-xs font-medium">
          To
          <Input
            type="time"
            className="h-9 px-2"
            disabled={!form.start_time}
            aria-invalid={badSpan || undefined}
            value={form.start_time ? form.end_time : ""}
            onChange={(e) => setForm({ ...form, end_time: e.target.value })}
          />
        </label>
      </div>
      <label className="flex flex-col gap-1 text-xs font-medium">
        Note (optional)
        <Input className="h-9 px-2" value={form.note} maxLength={500} onChange={(e) => setForm({ ...form, note: e.target.value })} />
      </label>
      {badSpan ? <p className="text-xs text-danger">The end time must be after the start time.</p> : null}
      {add.error ? <Alert tone="danger">{errorText(add.error)}</Alert> : null}
      {logged ? (
        <p role="status" className="text-xs text-muted-foreground">
          {logged}
        </p>
      ) : null}
      <Button type="submit" size="sm" variant="outline" disabled={add.isPending || badSpan || !(form.hours || span > 0)}>
        {add.isPending ? "Logging…" : "Log time"}
      </Button>
    </form>
  );
}

function Row({ label, children }: { label: string; children: ReactNode }) {
  return (
    <div className="flex flex-col gap-0.5">
      <span className="text-xs font-medium text-muted-foreground">{label}</span>
      <div>{children}</div>
    </div>
  );
}

/** A row whose content is a single form control, labelled by the caption. */
function ControlRow({ label, children }: { label: string; children: ReactNode }) {
  return (
    <label className="flex flex-col gap-0.5">
      <span className="text-xs font-medium text-muted-foreground">{label}</span>
      {children}
    </label>
  );
}
