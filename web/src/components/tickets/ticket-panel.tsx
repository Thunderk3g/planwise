"use client";

import { useMutation, useQueryClient } from "@tanstack/react-query";
import { ChevronDownIcon, ClockIcon } from "lucide-react";
import { useState } from "react";

import { ChoiceSelect } from "@/components/commit-inputs";
import { Field, FormActions } from "@/components/form";
import { Detail } from "@/components/issue/detail";
import { spanHours } from "@/components/issue/planning-panels";
import { hours } from "@/components/project/planning";
import { LevelSelect, SlaBadge, Stars, WaitingOnBadge } from "@/components/tickets/bits";
import { clientOptions, useClients } from "@/components/tickets/client-data";
import { Alert } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { Collapsible, CollapsibleContent, CollapsibleTrigger } from "@/components/ui/collapsible";
import { Input } from "@/components/ui/input";
import { apiPatch, apiPost, errorText } from "@/lib/api";
import { formatDateTime, todayIso } from "@/lib/format";
import { notify } from "@/lib/notify";
import { clientName } from "@/lib/tickets";
import type { Category, SupportLevel, Ticket } from "@/lib/types";

/**
 * On a ticket's issue page: who raised it, its client and level, SLA targets, time spent and how
 * it was rated. Agents who can edit the issue change the client and level here and log time.
 *
 * It sits above the item's Details, so it is kept short: the facts an agent acts on are always
 * shown, two to a row; the due times and the "Log time" form open when asked for.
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
    onSuccess: (next, changes) => {
      onChanged(next);
      notify.success(changes.level ? `Level changed to ${next.level}.` : `Client changed to ${clientName(next.client)}.`, { id: "ticket-panel" });
      void queryClient.invalidateQueries({ queryKey: ["queue", projectKey] });
      void queryClient.invalidateQueries({ queryKey: ["support"] });
      void queryClient.invalidateQueries({ queryKey: ["history", issueKey] });
    },
  });

  const [more, setMore] = useState(false);
  const [logging, setLogging] = useState(false);

  return (
    <section aria-labelledby="ticket-heading" className="flex min-w-0 flex-col gap-3 rounded-lg border border-t-2 border-t-primary bg-card p-4 text-sm shadow-xs">
      <div className="flex flex-wrap items-center justify-between gap-x-2 gap-y-1">
        <h2 id="ticket-heading" className="text-sm font-semibold whitespace-nowrap">
          Help desk ticket
        </h2>
        {category !== "done" ? <WaitingOnBadge waitingOn={ticket.waiting_on} audience="agent" /> : null}
      </div>
      <div className="grid grid-cols-2 gap-x-3 gap-y-3">
        <Detail label="Requester">
          <span className="font-medium">{ticket.requester.display_name}</span>
        </Detail>
        <Detail label="Request type">{ticket.request_type?.name ?? <span className="text-muted-foreground">None</span>}</Detail>
        {canWrite ? (
          <div className="col-span-2 grid grid-cols-[minmax(0,1fr)_5rem] gap-x-3">
            <Detail label="Client">
              {(props) => (
                <ChoiceSelect
                  {...props}
                  size="sm"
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
              )}
            </Detail>
            <Detail label="Level">
              {(props) => <LevelSelect {...props} size="sm" value={ticket.level} disabled={update.isPending} onChange={(level) => update.mutate({ level })} />}
            </Detail>
          </div>
        ) : (
          <>
            <Detail label="Client">
              {ticket.client ? ticket.client.name : <span className="text-muted-foreground">{clientName(null)}</span>}
            </Detail>
            <Detail label="Level">{ticket.level}</Detail>
          </>
        )}
        {update.error ? (
          <Alert variant="destructive" className="col-span-2">
            {errorText(update.error)}
          </Alert>
        ) : null}
        <Detail label="First response">
          <SlaBadge name="first_response" target={ticket.first_response} compact />
        </Detail>
        <Detail label="Resolution">
          <SlaBadge name="resolution" target={ticket.resolution} compact />
        </Detail>
        <Detail label={category === "done" ? "Time to resolve" : "Open for"}>
          <span className="tabular-nums">{hours(ticket.elapsed_hours)}</span>
        </Detail>
        <Detail label="Time logged">
          <span className="tabular-nums">{hours(ticket.logged_hours)}</span>
        </Detail>
        {ticket.satisfaction !== null ? (
          <div className="col-span-2">
            <Detail label="Satisfaction">
              <Stars value={ticket.satisfaction} />
              {ticket.satisfaction_comment ? <p className="mt-1 whitespace-pre-wrap text-muted-foreground">“{ticket.satisfaction_comment}”</p> : null}
            </Detail>
          </div>
        ) : null}
      </div>
      {canWrite ? (
        <Collapsible open={logging} onOpenChange={setLogging} className="flex flex-col gap-2">
          <CollapsibleTrigger asChild>
            <Button variant="outline" size="sm" className="justify-between">
              <span className="inline-flex items-center gap-2">
                <ClockIcon aria-hidden />
                Log time
              </span>
              <ChevronDownIcon aria-hidden className={logging ? "rotate-180" : undefined} />
            </Button>
          </CollapsibleTrigger>
          <CollapsibleContent>
            <QuickTimeLog issueKey={issueKey} onLogged={onTimeLogged} onCancel={() => setLogging(false)} />
          </CollapsibleContent>
        </Collapsible>
      ) : null}
      <Collapsible open={more} onOpenChange={setMore} className="flex flex-col gap-2">
        <CollapsibleTrigger asChild>
          <Button variant="ghost" size="sm" className="-mx-2 justify-between text-muted-foreground">
            {more ? "Hide due times and contact" : "Show due times and contact"}
            <ChevronDownIcon aria-hidden className={more ? "rotate-180" : undefined} />
          </Button>
        </CollapsibleTrigger>
        <CollapsibleContent className="flex flex-col gap-3">
          <Detail label="Requester's email">
            <a href={`mailto:${ticket.requester.email}`} className="block truncate text-primary hover:underline">
              {ticket.requester.email}
            </a>
          </Detail>
          <Detail label="First response target">
            {ticket.first_responded_at ? (
              <>Answered {formatDateTime(ticket.first_responded_at)}</>
            ) : ticket.first_response.due_at ? (
              <>Due {formatDateTime(ticket.first_response.due_at)}</>
            ) : (
              <span className="text-muted-foreground">No target</span>
            )}
          </Detail>
          <Detail label="Resolution target">
            {ticket.resolution.due_at ? <>Due {formatDateTime(ticket.resolution.due_at)}</> : <span className="text-muted-foreground">No target</span>}
          </Detail>
          <p className="text-xs text-muted-foreground">
            Replies reach the requester by notification. Internal notes and logged time stay inside the team.
          </p>
        </CollapsibleContent>
      </Collapsible>
    </section>
  );
}

/** A small form for the existing time-log route; the Time tab below lists and edits every entry. */
function QuickTimeLog({ issueKey, onLogged, onCancel }: { issueKey: string; onLogged: () => void; onCancel: () => void }) {
  const queryClient = useQueryClient();
  const [form, setForm] = useState({ hours: "", log_date: todayIso(), start_time: "", end_time: "", note: "" });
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
      notify.success(`${hours(form.hours ? Number(form.hours) : span)} logged.`);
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
      className="flex flex-col gap-3 rounded-md border bg-muted/40 p-3"
      onSubmit={(e) => {
        e.preventDefault();
        add.mutate();
      }}
    >
      <p className="text-xs text-muted-foreground">Give the hours, or a start and end time.</p>
      <div className="grid grid-cols-[5.5rem_minmax(0,1fr)] gap-2">
        <Field compact label="Hours">
          {(props) => (
            <Input
              {...props}
              type="number"
              min={0.25}
              max={24}
              step={0.25}
              required={!(span > 0)}
              placeholder={span > 0 ? String(span) : undefined}
              className="px-2"
              value={form.hours}
              onChange={(e) => setForm({ ...form, hours: e.target.value })}
            />
          )}
        </Field>
        <Field compact label="Day">
          {(props) => (
            <Input
              {...props}
              type="date"
              max={todayIso()}
              required
              className="px-2"
              value={form.log_date}
              onChange={(e) => setForm({ ...form, log_date: e.target.value })}
            />
          )}
        </Field>
      </div>
      <div className="grid grid-cols-2 gap-2">
        <Field compact label="From" optional>
          {(props) => <Input {...props} type="time" className="px-2" value={form.start_time} onChange={(e) => setForm({ ...form, start_time: e.target.value })} />}
        </Field>
        <Field compact label="To" error={badSpan ? "Must be after the start time." : undefined}>
          {(props) => (
            <Input
              {...props}
              type="time"
              className="px-2"
              disabled={!form.start_time}
              value={form.start_time ? form.end_time : ""}
              onChange={(e) => setForm({ ...form, end_time: e.target.value })}
            />
          )}
        </Field>
      </div>
      <Field compact label="Note" optional>
        {(props) => <Input {...props} className="px-2" value={form.note} maxLength={500} onChange={(e) => setForm({ ...form, note: e.target.value })} />}
      </Field>
      {add.error ? <Alert variant="destructive">{errorText(add.error)}</Alert> : null}
      <FormActions>
        <Button size="sm" variant="ghost" onClick={onCancel}>
          Cancel
        </Button>
        <Button type="submit" size="sm" disabled={add.isPending || badSpan || !(form.hours || span > 0)}>
          {add.isPending ? "Saving…" : "Save time"}
        </Button>
      </FormActions>
    </form>
  );
}
