"use client";

import { useMutation, useQueryClient } from "@tanstack/react-query";
import Link from "next/link";
import { useState, type ReactNode } from "react";

import { Avatar, Markdown, StatusBadge } from "@/components/issue/bits";
import { formatSize } from "@/components/issue/uploads";
import { MarkdownEditor } from "@/components/markdown-editor";
import { ErrorState, Loading } from "@/components/page";
import { useMe } from "@/components/session";
import { Stars, WaitingOnBadge } from "@/components/tickets/bits";
import { portalKeys, usePortalTicket } from "@/components/tickets/portal-data";
import { useDeskUploader } from "@/components/tickets/uploads";
import { Alert } from "@/components/ui/alert";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Dialog } from "@/components/ui/dialog";
import { Textarea } from "@/components/ui/input";
import { ApiError, apiPost, apiPut, errorText, fieldErrors } from "@/lib/api";
import { useDraft } from "@/lib/drafts";
import { formatDateTime, relativeTime } from "@/lib/format";
import { SATISFACTION_LABEL, portalAttachmentUrl } from "@/lib/tickets";
import type { PortalComment, PortalTicket } from "@/lib/types";
import { cn } from "@/lib/utils";

export function PortalTicketView({ issueKey }: { issueKey: string }) {
  const queryClient = useQueryClient();
  const ticket = usePortalTicket(issueKey);

  if (ticket.isPending) return <Loading />;
  // A failed refresh must not take the ticket (and a reply being written) off the screen;
  // a ticket that is no longer there is the one failure that does.
  const gone = ticket.error instanceof ApiError && ticket.error.status === 404;
  if (!ticket.data || gone) {
    if (gone) {
      return (
        <Alert tone="danger">
          We can&apos;t find the request {issueKey}. Only the person who raised a request can see it here.{" "}
          <Link href="/portal/tickets" className="font-medium underline">
            Go to My tickets
          </Link>
        </Alert>
      );
    }
    return <ErrorState error={ticket.error} />;
  }
  const data = ticket.data;

  const update = (next: PortalTicket) => {
    queryClient.setQueryData(portalKeys.ticket(issueKey), next);
    void queryClient.invalidateQueries({ queryKey: portalKeys.allTickets });
  };
  const reload = () => {
    void queryClient.invalidateQueries({ queryKey: portalKeys.ticket(issueKey) });
    void queryClient.invalidateQueries({ queryKey: portalKeys.allTickets });
  };

  return (
    <div className="flex flex-col gap-4">
      <nav aria-label="Breadcrumb" className="text-sm text-muted-foreground">
        <Link href="/portal/tickets" className="hover:underline">
          My tickets
        </Link>
        {" / "}
        <span>{data.key}</span>
      </nav>
      <div className="flex flex-col gap-2">
        <h1 className="text-[1.375rem] leading-tight font-bold tracking-tight break-words sm:text-[1.625rem]">
          <span className="mr-2 font-mono text-base text-muted-foreground">{data.key}</span>
          {data.title}
        </h1>
        <div className="flex flex-wrap items-center gap-2">
          <StatusBadge status={data.status} />
          {data.resolved ? null : <WaitingOnBadge waitingOn={data.waiting_on} audience="portal" />}
        </div>
      </div>
      <div className="grid gap-6 lg:grid-cols-[minmax(0,1fr)_18rem]">
        <div className="flex min-w-0 flex-col gap-6">
          <section aria-labelledby="request-heading" className="flex flex-col gap-2">
            <h2 id="request-heading" className="text-lg font-semibold">
              Your request
            </h2>
            <Markdown html={data.description_html} />
          </section>
          {data.attachments.length ? (
            <section aria-labelledby="files-heading" className="flex flex-col gap-2">
              <h2 id="files-heading" className="text-lg font-semibold">
                Files
              </h2>
              <ul className="flex flex-col divide-y rounded-md border bg-card">
                {data.attachments.map((file) => (
                  <li key={file.id} className="flex flex-wrap items-center justify-between gap-2 px-3 py-2 text-sm">
                    <a href={file.url || portalAttachmentUrl(file.id)} className="min-w-0 truncate font-medium hover:underline" download={file.filename}>
                      {file.filename}
                    </a>
                    <span className="text-muted-foreground">{formatSize(file.size_bytes)}</span>
                  </li>
                ))}
              </ul>
            </section>
          ) : null}
          <Conversation ticket={data} onReplied={reload} />
        </div>
        <aside className="flex flex-col gap-4 lg:self-start" aria-label="Request details">
          <div className="flex flex-col gap-3 rounded-lg border bg-card p-4 text-sm">
            <Detail label="Team">{data.desk.name}</Detail>
            <Detail label="Request type">{data.request_type?.name ?? <span className="text-muted-foreground">Not set</span>}</Detail>
            <Detail label="Handled by">
              {data.assignee ? data.assignee.display_name : <span className="text-muted-foreground">Not assigned yet</span>}
            </Detail>
            <Detail label="Raised by">{data.requester.display_name}</Detail>
            <Detail label="Raised">{formatDateTime(data.created_at)}</Detail>
            <Detail label="Last update">{formatDateTime(data.updated_at)}</Detail>
            {data.resolved_at ? <Detail label="Resolved">{formatDateTime(data.resolved_at)}</Detail> : null}
          </div>
          {data.resolved ? <Rating ticket={data} onSaved={update} /> : <ResolveButton ticket={data} onResolved={update} />}
        </aside>
      </div>
    </div>
  );
}

function Detail({ label, children }: { label: string; children: ReactNode }) {
  return (
    <div className="flex flex-col gap-0.5">
      <span className="text-xs font-medium text-muted-foreground">{label}</span>
      <span>{children}</span>
    </div>
  );
}

function Conversation({ ticket, onReplied }: { ticket: PortalTicket; onReplied: () => void }) {
  const me = useMe();
  const draft = useDraft<string>(me.user.id, `portal:ticket:${ticket.key}:reply`, "");
  const uploader = useDeskUploader(ticket.desk.key);
  const send = useMutation({
    mutationFn: (body: string) => apiPost<PortalComment>(`/portal/tickets/${encodeURIComponent(ticket.key)}/comments`, { body }),
    onSuccess: (_comment, sent) => {
      // Text typed while the reply was on its way is already the next reply: it stays.
      if (draft.value === sent) {
        draft.clear();
        draft.reset("");
      }
      onReplied();
    },
  });
  const errors = fieldErrors(send.error);

  return (
    <section aria-labelledby="conversation-heading" className="flex flex-col gap-4">
      <h2 id="conversation-heading" className="text-lg font-semibold">
        Conversation
      </h2>
      {ticket.comments.length === 0 ? (
        <p className="text-sm text-muted-foreground">No replies yet. The team will answer here, and we&apos;ll let you know.</p>
      ) : (
        <ol className="flex flex-col gap-4">
          {ticket.comments.map((comment) => (
            <li
              key={comment.id}
              className={cn("flex gap-3 rounded-lg border p-3", comment.is_agent ? "bg-muted/40" : "bg-card")}
            >
              <Avatar name={comment.author.display_name} className="mt-0.5 h-8 w-8 text-xs" />
              <div className="flex min-w-0 flex-1 flex-col gap-1">
                <div className="flex flex-wrap items-center gap-x-2 gap-y-1 text-sm">
                  <strong>{comment.author.id === me.user.id ? "You" : comment.author.display_name}</strong>
                  {comment.is_agent ? <Badge tone="in_progress">Support team</Badge> : null}
                  <time dateTime={comment.created_at} title={formatDateTime(comment.created_at)} className="text-xs text-muted-foreground">
                    {relativeTime(comment.created_at)}
                  </time>
                </div>
                <Markdown html={comment.body_html} className="text-sm" />
              </div>
            </li>
          ))}
        </ol>
      )}
      <form
        className="flex flex-col gap-2"
        onSubmit={(e) => {
          e.preventDefault();
          send.mutate(draft.value);
        }}
      >
        {ticket.resolved ? (
          <Alert tone="info">This request is resolved. Sending a reply opens it again.</Alert>
        ) : ticket.waiting_on === "requester" ? (
          <Alert tone="warn">The team is waiting for your reply.</Alert>
        ) : null}
        <MarkdownEditor
          label="Reply"
          value={draft.value}
          onChange={draft.setValue}
          onUpload={uploader}
          rows={4}
          placeholder="Write a reply. You can attach files."
        />
        {send.error ? <Alert tone="danger">{errors.body ?? errorText(send.error)}</Alert> : null}
        <div>
          <Button type="submit" disabled={send.isPending || !draft.value.trim()}>
            {send.isPending ? "Sending…" : ticket.resolved ? "Reply and reopen" : "Send reply"}
          </Button>
        </div>
      </form>
    </section>
  );
}

function ResolveButton({ ticket, onResolved }: { ticket: PortalTicket; onResolved: (t: PortalTicket) => void }) {
  const [confirming, setConfirming] = useState(false);
  const resolve = useMutation({
    mutationFn: () => apiPost<PortalTicket>(`/portal/tickets/${encodeURIComponent(ticket.key)}/resolve`),
    onSuccess: (next) => {
      setConfirming(false);
      onResolved(next);
    },
  });
  return (
    <div className="flex flex-col gap-2 rounded-lg border bg-card p-4 text-sm">
      <p className="text-muted-foreground">Sorted it out, or don&apos;t need help any more?</p>
      <Button variant="outline" onClick={() => setConfirming(true)}>
        Mark as resolved
      </Button>
      <Dialog
        open={confirming}
        onClose={() => setConfirming(false)}
        title={`Mark ${ticket.key} as resolved?`}
        description="The team stops working on it. If you need more help later, reply to open it again."
      >
        {resolve.error ? <Alert tone="danger">{errorText(resolve.error)}</Alert> : null}
        <div className="flex justify-end gap-2">
          <Button variant="ghost" onClick={() => setConfirming(false)}>
            Cancel
          </Button>
          <Button disabled={resolve.isPending} onClick={() => resolve.mutate()}>
            {resolve.isPending ? "Resolving…" : "Mark as resolved"}
          </Button>
        </div>
      </Dialog>
    </div>
  );
}

function Rating({ ticket, onSaved }: { ticket: PortalTicket; onSaved: (t: PortalTicket) => void }) {
  const [editing, setEditing] = useState(ticket.satisfaction === null);
  const [value, setValue] = useState<number | null>(ticket.satisfaction);
  const [comment, setComment] = useState(ticket.satisfaction_comment);
  const save = useMutation({
    mutationFn: () =>
      apiPut<PortalTicket>(`/portal/tickets/${encodeURIComponent(ticket.key)}/rating`, {
        satisfaction: value,
        comment: comment.trim(),
      }),
    onSuccess: (next) => {
      setEditing(false);
      onSaved(next);
    },
  });

  if (!editing && ticket.satisfaction !== null) {
    return (
      <div className="flex flex-col gap-2 rounded-lg border bg-card p-4 text-sm">
        <span className="font-medium">Your rating</span>
        <Stars value={ticket.satisfaction} />
        {ticket.satisfaction_comment ? <p className="whitespace-pre-wrap text-muted-foreground">“{ticket.satisfaction_comment}”</p> : null}
        <Button variant="link" size="sm" className="self-start" onClick={() => setEditing(true)}>
          Change rating
        </Button>
      </div>
    );
  }

  return (
    <form
      className="flex flex-col gap-3 rounded-lg border bg-card p-4 text-sm"
      onSubmit={(e) => {
        e.preventDefault();
        if (value !== null) save.mutate();
      }}
    >
      <fieldset className="flex flex-col gap-2">
        <legend className="mb-1 font-medium">How did we do?</legend>
        <div className="flex gap-1">
          {[1, 2, 3, 4, 5].map((n) => (
            <label
              key={n}
              title={SATISFACTION_LABEL[n]}
              className={cn(
                "flex h-10 w-10 cursor-pointer items-center justify-center rounded-md border text-xl has-[:focus-visible]:ring-2 has-[:focus-visible]:ring-ring",
                value !== null && n <= value ? "border-amber-400 bg-amber-50 text-amber-500 dark:bg-amber-950" : "text-muted-foreground",
              )}
            >
              <input
                type="radio"
                name={`rating-${ticket.key}`}
                value={n}
                checked={value === n}
                onChange={() => setValue(n)}
                className="sr-only"
              />
              <span aria-hidden>★</span>
              <span className="sr-only">
                {n} of 5, {SATISFACTION_LABEL[n]}
              </span>
            </label>
          ))}
        </div>
        {value !== null ? <span className="text-muted-foreground">{SATISFACTION_LABEL[value]}</span> : null}
      </fieldset>
      <label className="flex flex-col gap-1.5">
        <span className="font-medium">Anything to add? (optional)</span>
        <Textarea value={comment} maxLength={1000} rows={3} onChange={(e) => setComment(e.target.value)} />
      </label>
      {save.error ? <Alert tone="danger">{errorText(save.error)}</Alert> : null}
      <div className="flex gap-2">
        <Button type="submit" size="sm" disabled={value === null || save.isPending}>
          {save.isPending ? "Saving…" : "Send rating"}
        </Button>
        {ticket.satisfaction !== null ? (
          <Button
            size="sm"
            variant="ghost"
            onClick={() => {
              setEditing(false);
              setValue(ticket.satisfaction);
              setComment(ticket.satisfaction_comment);
            }}
          >
            Cancel
          </Button>
        ) : null}
      </div>
    </form>
  );
}
