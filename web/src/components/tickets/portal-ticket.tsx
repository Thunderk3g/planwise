"use client";

import { useMutation, useQueryClient } from "@tanstack/react-query";
import { CircleCheckIcon, PaperclipIcon, SendIcon, StarIcon } from "lucide-react";
import Link from "next/link";
import { useState } from "react";

import { ConfirmDialog } from "@/components/confirm-dialog";
import { Field, FormActions } from "@/components/form";
import { Markdown, StatusBadge } from "@/components/issue/bits";
import { Detail } from "@/components/issue/detail";
import { formatSize } from "@/components/issue/uploads";
import { MarkdownEditor } from "@/components/markdown-editor";
import { CardSkeleton, ErrorState, PageHeader, PageSkeleton, Section } from "@/components/page";
import { useMe } from "@/components/session";
import { Stars, WaitingOnBadge } from "@/components/tickets/bits";
import { portalKeys, usePortalTicket } from "@/components/tickets/portal-data";
import { useDeskUploader } from "@/components/tickets/uploads";
import { Alert, AlertActions } from "@/components/ui/alert";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from "@/components/ui/card";
import { Textarea } from "@/components/ui/textarea";
import { UserAvatar } from "@/components/user-avatar";
import { ApiError, apiPost, apiPut, errorText, fieldErrors } from "@/lib/api";
import { useDraft } from "@/lib/drafts";
import { formatDateTime, relativeTime } from "@/lib/format";
import { notify } from "@/lib/notify";
import { SATISFACTION_LABEL, portalAttachmentUrl } from "@/lib/tickets";
import type { PortalComment, PortalTicket } from "@/lib/types";
import { cn } from "@/lib/utils";

export function PortalTicketView({ issueKey }: { issueKey: string }) {
  const queryClient = useQueryClient();
  const ticket = usePortalTicket(issueKey);

  if (ticket.isPending) {
    return (
      <PageSkeleton>
        <div className="grid gap-6 lg:grid-cols-[minmax(0,1fr)_18rem]">
          <CardSkeleton lines={5} />
          <CardSkeleton lines={4} />
        </div>
      </PageSkeleton>
    );
  }
  // A failed refresh must not take the ticket (and a reply being written) off the screen;
  // a ticket that is no longer there is the one failure that does.
  const gone = ticket.error instanceof ApiError && ticket.error.status === 404;
  if (!ticket.data || gone) {
    if (gone) {
      return (
        <Alert variant="destructive">
          We can&apos;t find the request {issueKey}. Only the person who raised a request can see it here.
          <AlertActions>
            <Button asChild size="sm" variant="outline">
              <Link href="/portal/tickets">Go to My tickets</Link>
            </Button>
          </AlertActions>
        </Alert>
      );
    }
    return <ErrorState error={ticket.error} onRetry={() => void ticket.refetch()} />;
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
    <>
      <PageHeader
        breadcrumbs={[{ label: "My tickets", href: "/portal/tickets" }, { label: data.key }]}
        title={<span className="break-words">{data.title}</span>}
        description={
          <span className="flex flex-wrap items-center gap-2">
            <span className="font-mono text-xs">{data.key}</span>
            <StatusBadge status={data.status} />
            {data.resolved ? null : <WaitingOnBadge waitingOn={data.waiting_on} audience="portal" />}
          </span>
        }
      />
      <div className="grid gap-6 lg:grid-cols-[minmax(0,1fr)_18rem]">
        <div className="flex min-w-0 flex-col gap-6">
          <Section title="Your request">
            <div className="rounded-lg border bg-card p-4 shadow-xs">
              <Markdown html={data.description_html} />
            </div>
          </Section>
          {data.attachments.length ? (
            <Section title="Files">
              <ul className="flex flex-col divide-y rounded-lg border bg-card shadow-xs">
                {data.attachments.map((file) => (
                  <li key={file.id} className="flex items-center gap-2 px-3 py-2 text-sm">
                    <PaperclipIcon aria-hidden className="size-4 shrink-0 text-muted-foreground" />
                    <a href={file.url || portalAttachmentUrl(file.id)} className="min-w-0 flex-1 truncate font-medium hover:underline" download={file.filename}>
                      {file.filename}
                    </a>
                    <span className="shrink-0 text-muted-foreground tabular-nums">{formatSize(file.size_bytes)}</span>
                  </li>
                ))}
              </ul>
            </Section>
          ) : null}
          <Conversation ticket={data} onReplied={reload} />
        </div>
        <aside className="flex min-w-0 flex-col gap-4 lg:self-start" aria-label="Request details">
          {data.resolved ? <Rating ticket={data} onSaved={update} /> : <ResolveButton ticket={data} onResolved={update} />}
          <Card>
            <CardHeader>
              <CardTitle>Details</CardTitle>
            </CardHeader>
            <CardContent className="grid grid-cols-2 gap-x-3 gap-y-4 lg:grid-cols-1">
              <Detail label="Team">{data.desk.name}</Detail>
              <Detail label="Request type">{data.request_type?.name ?? <span className="text-muted-foreground">Not set</span>}</Detail>
              <Detail label="Handled by">
                {data.assignee ? data.assignee.display_name : <span className="text-muted-foreground">Not assigned yet</span>}
              </Detail>
              <Detail label="Raised by">{data.requester.display_name}</Detail>
              <Detail label="Raised">{formatDateTime(data.created_at)}</Detail>
              <Detail label="Last update">{formatDateTime(data.updated_at)}</Detail>
              {data.resolved_at ? <Detail label="Resolved">{formatDateTime(data.resolved_at)}</Detail> : null}
            </CardContent>
          </Card>
        </aside>
      </div>
    </>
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
      notify.success(ticket.resolved ? "Reply sent. Your request is open again." : "Reply sent.");
    },
  });
  const errors = fieldErrors(send.error);

  return (
    <Section title="Conversation">
      {ticket.comments.length === 0 ? (
        <p className="text-sm text-muted-foreground">No replies yet. The team will answer here, and we&apos;ll let you know.</p>
      ) : (
        <ol className="flex flex-col gap-3">
          {ticket.comments.map((comment) => {
            const mine = comment.author.id === me.user.id;
            return (
              <li key={comment.id} className={cn("flex gap-3 rounded-lg border p-3 shadow-xs", comment.is_agent ? "bg-muted/60" : "bg-card")}>
                <UserAvatar name={comment.author.display_name} size="default" className="mt-0.5" />
                <div className="flex min-w-0 flex-1 flex-col gap-1">
                  <div className="flex flex-wrap items-center gap-x-2 gap-y-1 text-sm">
                    <strong className="font-semibold">{mine ? "You" : comment.author.display_name}</strong>
                    {comment.is_agent ? <Badge variant="in_progress">Support team</Badge> : null}
                    <time dateTime={comment.created_at} title={formatDateTime(comment.created_at)} className="text-xs text-muted-foreground">
                      {relativeTime(comment.created_at)}
                    </time>
                  </div>
                  <Markdown html={comment.body_html} className="text-sm" />
                </div>
              </li>
            );
          })}
        </ol>
      )}
      <form
        className="flex flex-col gap-3"
        onSubmit={(e) => {
          e.preventDefault();
          send.mutate(draft.value);
        }}
      >
        {ticket.resolved ? (
          <Alert variant="info">This request is resolved. Sending a reply opens it again.</Alert>
        ) : ticket.waiting_on === "requester" ? (
          <Alert variant="warning">The team is waiting for your reply.</Alert>
        ) : null}
        <MarkdownEditor
          label="Reply"
          value={draft.value}
          onChange={draft.setValue}
          onUpload={uploader}
          rows={4}
          placeholder="Write a reply. You can attach files."
        />
        {send.error ? <Alert variant="destructive">{errors.body ?? errorText(send.error)}</Alert> : null}
        <FormActions className="sm:justify-start">
          <Button type="submit" disabled={send.isPending || !draft.value.trim()}>
            <SendIcon aria-hidden />
            {send.isPending ? "Sending…" : ticket.resolved ? "Reply and reopen" : "Send reply"}
          </Button>
        </FormActions>
      </form>
    </Section>
  );
}

function ResolveButton({ ticket, onResolved }: { ticket: PortalTicket; onResolved: (t: PortalTicket) => void }) {
  const [confirming, setConfirming] = useState(false);
  const resolve = useMutation({
    mutationFn: () => apiPost<PortalTicket>(`/portal/tickets/${encodeURIComponent(ticket.key)}/resolve`),
    onSuccess: (next) => {
      setConfirming(false);
      onResolved(next);
      notify.success("Request marked as resolved.");
    },
  });
  return (
    <Card>
      <CardHeader>
        <CardTitle>All sorted?</CardTitle>
        <CardDescription>If you no longer need help, you can close this request yourself.</CardDescription>
      </CardHeader>
      <CardContent>
        <Button variant="outline" className="w-full" onClick={() => setConfirming(true)}>
          <CircleCheckIcon aria-hidden />
          Mark as resolved
        </Button>
      </CardContent>
      <ConfirmDialog
        open={confirming}
        onOpenChange={setConfirming}
        title={`Mark ${ticket.key} as resolved?`}
        description="The team stops working on it. If you need more help later, reply to open it again."
        confirmLabel={resolve.isPending ? "Resolving…" : "Mark as resolved"}
        pending={resolve.isPending}
        error={resolve.error}
        onConfirm={() => resolve.mutate()}
      />
    </Card>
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
      notify.success("Rating saved. Thank you.");
    },
  });

  if (!editing && ticket.satisfaction !== null) {
    return (
      <Card>
        <CardHeader>
          <CardTitle>Your rating</CardTitle>
        </CardHeader>
        <CardContent className="flex flex-col items-start gap-2 text-sm">
          <Stars value={ticket.satisfaction} />
          {ticket.satisfaction_comment ? <p className="break-words whitespace-pre-wrap text-muted-foreground">“{ticket.satisfaction_comment}”</p> : null}
          <Button variant="outline" size="sm" onClick={() => setEditing(true)}>
            Change rating
          </Button>
        </CardContent>
      </Card>
    );
  }

  return (
    <Card className="border-primary/40">
      <CardHeader>
        <CardTitle>How did we do?</CardTitle>
        <CardDescription>This request is resolved. Tell the team how it went.</CardDescription>
      </CardHeader>
      <CardContent>
        <form
          className="flex flex-col gap-4"
          onSubmit={(e) => {
            e.preventDefault();
            if (value !== null) save.mutate();
          }}
        >
          <fieldset className="flex flex-col gap-1.5">
            <legend className="sr-only">Rating, from 1 to 5 stars</legend>
            <div className="flex gap-1">
              {[1, 2, 3, 4, 5].map((n) => (
                <label
                  key={n}
                  title={SATISFACTION_LABEL[n]}
                  className={cn(
                    "flex size-10 cursor-pointer items-center justify-center rounded-md border hover:border-ring has-focus-visible:border-ring has-focus-visible:ring-[3px] has-focus-visible:ring-ring/50",
                    value !== null && n <= value ? "border-warning/60 bg-warning/10 text-warning" : "text-muted-foreground",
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
                  <StarIcon aria-hidden className={cn("size-5", value !== null && n <= value && "fill-current")} />
                  <span className="sr-only">
                    {n} of 5, {SATISFACTION_LABEL[n]}
                  </span>
                </label>
              ))}
            </div>
            <span className="min-h-5 text-sm text-muted-foreground">{value !== null ? SATISFACTION_LABEL[value] : "Choose 1 to 5 stars."}</span>
          </fieldset>
          <Field label="Anything to add?" optional>
            {(props) => <Textarea {...props} value={comment} maxLength={1000} rows={3} onChange={(e) => setComment(e.target.value)} />}
          </Field>
          {save.error ? <Alert variant="destructive">{errorText(save.error)}</Alert> : null}
          <FormActions>
            {ticket.satisfaction !== null ? (
              <Button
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
            <Button type="submit" disabled={value === null || save.isPending}>
              {save.isPending ? "Saving…" : "Send rating"}
            </Button>
          </FormActions>
        </form>
      </CardContent>
    </Card>
  );
}
