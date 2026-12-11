"use client";

import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { LockIcon, MessageSquareReplyIcon, SendIcon } from "lucide-react";
import { useId } from "react";

import { useConfirm } from "@/components/confirm-dialog";
import { FormActions } from "@/components/form";
import { Markdown } from "@/components/issue/bits";
import { useUploader } from "@/components/issue/uploads";
import { MarkdownEditor, type MentionPerson } from "@/components/markdown-editor";
import { ErrorState, ListSkeleton } from "@/components/page";
import { useMe } from "@/components/session";
import { UserAvatar } from "@/components/user-avatar";
import { Alert } from "@/components/ui/alert";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { RadioGroup, RadioGroupItem } from "@/components/ui/radio-group";
import { apiDelete, apiGet, apiPatch, apiPost, errorText } from "@/lib/api";
import { useDraft, useTextDraft } from "@/lib/drafts";
import { formatDate, formatDateTime, relativeTime } from "@/lib/format";
import { notify } from "@/lib/notify";
import { composerMode, restoredDraftNote } from "@/lib/tickets";
import type { Comment, IssueDetail } from "@/lib/types";
import { cn } from "@/lib/utils";

export function Comments({ issue, canWrite, people }: { issue: IssueDetail; canWrite: boolean; people: MentionPerson[] }) {
  const queryClient = useQueryClient();
  const key = ["comments", issue.key];
  const comments = useQuery({ queryKey: key, queryFn: () => apiGet<Comment[]>(`/issues/${issue.key}/comments`) });
  const refresh = () => {
    void queryClient.invalidateQueries({ queryKey: key });
    void queryClient.invalidateQueries({ queryKey: ["history", issue.key] });
    void queryClient.invalidateQueries({ queryKey: ["attachments", issue.key] });
    // A reply changes the ticket (who it waits on, first response).
    if (issue.ticket) void queryClient.invalidateQueries({ queryKey: ["issue", issue.key] });
  };
  if (comments.isPending) return <ListSkeleton rows={2} />;
  if (comments.error) return <ErrorState error={comments.error} onRetry={() => void comments.refetch()} />;
  return (
    <div className="flex flex-col gap-5">
      {comments.data.length === 0 ? (
        <p className="text-sm text-muted-foreground">{canWrite ? "No comments yet. Write the first one below." : "No comments yet."}</p>
      ) : null}
      <ol className="flex flex-col gap-5 empty:hidden">
        {comments.data.map((comment) => (
          <CommentItem key={comment.id} comment={comment} issue={issue} canWrite={canWrite} people={people} onChanged={refresh} />
        ))}
      </ol>
      {canWrite ? <Composer issue={issue} people={people} onSaved={refresh} /> : null}
    </div>
  );
}

function Composer({ issue, people, onSaved }: { issue: IssueDetail; people: MentionPerson[]; onSaved: () => void }) {
  const me = useMe();
  // Who the text is for (the requester, or the team only) is kept in the draft with the text.
  // Kept apart, a note written for the team came back after a reload under "Reply to
  // requester", one click away from being sent to the customer.
  const draft = useTextDraft<{ internal: boolean | null }>(me.user.id, `issue:${issue.id}:comment`, { internal: null });
  const uploader = useUploader(issue.project.key);
  // On a help-desk ticket the agent chooses who sees the comment: the requester, or the team only.
  const isTicket = !!issue.ticket;
  const restoredText = draft.restored && draft.text.trim() !== "";
  const mode = composerMode(isTicket, draft.extra.internal, restoredText);
  const internal = mode.internal;
  const restoredNote = isTicket && restoredText ? restoredDraftNote(mode, issue.ticket!.requester.display_name) : null;
  const save = useMutation({
    mutationFn: (sent: { text: string; internal: boolean }) =>
      apiPost<Comment>(`/issues/${issue.key}/comments`, isTicket ? { body_md: sent.text, is_internal: sent.internal } : { body_md: sent.text }),
    onSuccess: (_comment, sent) => {
      // The next one starts in the mode just used, as before; nothing is stored until it is typed.
      // Text typed while this one was on its way is already the next one: it stays, with its mode.
      if (draft.text === sent.text) draft.clear(isTicket ? { internal } : undefined);
      onSaved();
      notify.success(!isTicket ? "Comment added." : sent.internal ? "Internal note added." : "Reply sent.");
    },
  });
  const label = !isTicket ? "Add a comment" : internal ? "Add an internal note" : `Reply to ${issue.ticket!.requester.display_name}`;
  return (
    <form
      className={cn(
        "flex flex-col gap-2",
        // On a ticket the composer is a box, and the box turns amber for an internal note.
        isTicket && "rounded-lg border p-3",
        isTicket && (internal ? "border-warning/60 bg-warning/10" : "bg-card"),
      )}
      onSubmit={(e) => {
        e.preventDefault();
        save.mutate({ text: draft.text, internal });
      }}
    >
      {isTicket ? (
        <AudienceSwitch internal={internal} onChange={(next) => draft.setExtra({ internal: next })} requester={issue.ticket!.requester.display_name} />
      ) : null}
      <MarkdownEditor
        label={label}
        value={draft.text}
        onChange={(text) => (isTicket && !mode.unknown ? draft.setBoth(text, { internal }) : draft.setText(text))}
        people={people}
        onUpload={uploader}
        rows={4}
        placeholder={isTicket && !internal ? "Write a reply to the requester." : "Add a comment. Type @ to mention someone."}
      />
      {restoredNote ? <Alert variant={internal ? "warning" : "info"}>{restoredNote}</Alert> : null}
      {save.error ? <Alert variant="destructive">{errorText(save.error)}</Alert> : null}
      <FormActions className="sm:justify-start">
        <Button
          type="submit"
          disabled={save.isPending || !draft.text.trim()}
          className={cn(isTicket && internal && "bg-warning text-background hover:bg-warning/90")}
        >
          {!isTicket ? null : internal ? <LockIcon aria-hidden /> : <SendIcon aria-hidden />}
          {save.isPending ? "Posting…" : !isTicket ? "Comment" : internal ? "Add internal note" : "Send reply"}
        </Button>
      </FormActions>
    </form>
  );
}

/**
 * On a ticket: who the comment is for. Two cards, one chosen; each says in a line who will see
 * it. The internal one turns amber, like the composer around it and the note once posted.
 */
function AudienceSwitch({ internal, onChange, requester }: { internal: boolean; onChange: (internal: boolean) => void; requester: string }) {
  const id = useId();
  const options = [
    {
      value: "reply",
      label: "Reply to requester",
      description: `${requester} sees it in the help portal and gets a notification.`,
      icon: MessageSquareReplyIcon,
      checked: "has-data-[state=checked]:border-primary has-data-[state=checked]:bg-selected",
    },
    {
      value: "internal",
      label: "Internal note",
      description: "Only people in this project see it. The requester isn't told.",
      icon: LockIcon,
      checked: "has-data-[state=checked]:border-warning has-data-[state=checked]:bg-warning/15",
    },
  ];
  return (
    <RadioGroup
      aria-label="Who sees this"
      value={internal ? "internal" : "reply"}
      onValueChange={(value) => onChange(value === "internal")}
      className="grid gap-2 sm:grid-cols-2"
    >
      {options.map((option) => {
        const Icon = option.icon;
        return (
          <label
            key={option.value}
            htmlFor={`${id}-${option.value}`}
            className={cn(
              "flex cursor-pointer items-start gap-2.5 rounded-lg border bg-card p-3 hover:border-ring has-focus-visible:ring-[3px] has-focus-visible:ring-ring/50",
              option.checked,
            )}
          >
            <RadioGroupItem id={`${id}-${option.value}`} value={option.value} className="mt-0.5" />
            <span className="flex min-w-0 flex-col gap-0.5">
              <span className="flex items-center gap-1.5 text-sm leading-snug font-semibold">
                <Icon aria-hidden className="size-4 shrink-0" />
                {option.label}
              </span>
              <span className="text-xs text-muted-foreground">{option.description}</span>
            </span>
          </label>
        );
      })}
    </RadioGroup>
  );
}

function CommentItem({
  comment,
  issue,
  canWrite,
  people,
  onChanged,
}: {
  comment: Comment;
  issue: IssueDetail;
  canWrite: boolean;
  people: MentionPerson[];
  onChanged: () => void;
}) {
  const me = useMe();
  const draft = useDraft<string | null>(me.user.id, `comment:${comment.id}`, null);
  const uploader = useUploader(issue.project.key);
  const confirm = useConfirm();
  const edit = useMutation({
    mutationFn: (body: string) => apiPatch<Comment>(`/comments/${comment.id}`, { body_md: body }),
    onSuccess: () => {
      draft.clear();
      draft.reset(null);
      onChanged();
      notify.success("Comment saved.");
    },
  });
  const remove = useMutation({
    mutationFn: () => apiDelete(`/comments/${comment.id}`),
    onSuccess: () => {
      onChanged();
      notify.success("Comment deleted.");
    },
  });
  const name = comment.author?.display_name ?? "Someone";

  if (comment.deleted_at) {
    return (
      <li className="text-sm text-muted-foreground">
        Comment deleted by {comment.deleted_by?.display_name ?? "someone"} on {formatDate(comment.deleted_at)}.
      </li>
    );
  }
  return (
    <li className={cn("flex gap-3", comment.is_internal && "rounded-lg border-l-4 border-warning bg-warning/10 p-2")}>
      <UserAvatar name={name} size="default" className="mt-0.5" />
      <div className="flex min-w-0 flex-1 flex-col gap-1">
        <div className="flex flex-wrap items-baseline gap-x-2 text-sm">
          <strong className="font-semibold">{name}</strong>
          <time dateTime={comment.created_at} title={formatDateTime(comment.created_at)} className="text-xs text-muted-foreground">
            {relativeTime(comment.created_at)}
          </time>
          {comment.edited_at ? <span className="text-xs text-muted-foreground">(edited)</span> : null}
          {comment.is_internal ? (
            <Badge variant="warning" title="Only people in this project see this">
              Internal note
            </Badge>
          ) : null}
        </div>
        {draft.value !== null ? (
          <div className="flex flex-col gap-2">
            <MarkdownEditor label="Edit comment" value={draft.value} onChange={draft.setValue} people={people} onUpload={uploader} rows={4} autoFocus />
            {edit.error ? <Alert variant="destructive">{errorText(edit.error)}</Alert> : null}
            <FormActions className="sm:justify-start">
              <Button size="sm" disabled={edit.isPending} onClick={() => edit.mutate(draft.value ?? "")}>
                {edit.isPending ? "Saving…" : "Save"}
              </Button>
              <Button
                size="sm"
                variant="ghost"
                onClick={() => {
                  draft.clear();
                  draft.reset(null);
                }}
              >
                Cancel
              </Button>
            </FormActions>
          </div>
        ) : (
          <Markdown html={comment.body_html} className="text-sm" />
        )}
        {canWrite && draft.value === null && (comment.can_edit || comment.can_delete) ? (
          <div className="-ml-2 flex gap-1">
            {comment.can_edit ? (
              <Button size="xs" variant="ghost" className="text-muted-foreground" onClick={() => draft.setValue(comment.body_md ?? "")}>
                Edit
              </Button>
            ) : null}
            {comment.can_delete ? (
              <Button
                size="xs"
                variant="ghost"
                className="text-muted-foreground"
                disabled={remove.isPending}
                onClick={async () => {
                  const ok = await confirm({
                    title: "Delete this comment?",
                    description: "People will see that a comment was deleted, but not what it said.",
                    confirmLabel: "Delete",
                    destructive: true,
                  });
                  if (ok) remove.mutate();
                }}
              >
                Delete
              </Button>
            ) : null}
          </div>
        ) : null}
        {remove.error ? <Alert variant="destructive">{errorText(remove.error)}</Alert> : null}
      </div>
    </li>
  );
}
