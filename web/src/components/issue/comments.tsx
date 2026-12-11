"use client";

import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";

import { Avatar, Markdown } from "@/components/issue/bits";
import { useUploader } from "@/components/issue/uploads";
import { MarkdownEditor, type MentionPerson } from "@/components/markdown-editor";
import { ErrorState, Loading } from "@/components/page";
import { useMe } from "@/components/session";
import { Alert } from "@/components/ui/alert";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { apiDelete, apiGet, apiPatch, apiPost, errorText } from "@/lib/api";
import { useDraft, useTextDraft } from "@/lib/drafts";
import { formatDate, formatDateTime, relativeTime } from "@/lib/format";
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
  if (comments.isPending) return <Loading />;
  if (comments.error) return <ErrorState error={comments.error} />;
  return (
    <div className="flex flex-col gap-4">
      {comments.data.length === 0 ? <p className="text-sm text-muted-foreground">No comments yet.</p> : null}
      <ol className="flex flex-col gap-4">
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
    },
  });
  const label = !isTicket ? "Add a comment" : internal ? "Add an internal note" : `Reply to ${issue.ticket!.requester.display_name}`;
  return (
    <form
      className={cn("flex flex-col gap-2", isTicket && internal && "rounded-lg border border-amber-400/70 bg-amber-50/60 p-3 dark:bg-amber-950/40")}
      onSubmit={(e) => {
        e.preventDefault();
        save.mutate({ text: draft.text, internal });
      }}
    >
      {isTicket ? (
        <fieldset className="flex flex-col gap-1">
          <legend className="sr-only">Who sees this</legend>
          <div className="inline-flex self-start rounded-md border p-0.5">
            {[
              { value: false, label: "Reply to requester" },
              { value: true, label: "Internal note" },
            ].map((option) => (
              <label
                key={option.label}
                className={cn(
                  "cursor-pointer rounded px-3 py-1 text-sm has-[:focus-visible]:ring-2 has-[:focus-visible]:ring-ring",
                  internal === option.value ? "bg-accent font-medium" : "text-muted-foreground hover:text-foreground",
                )}
              >
                <input
                  type="radio"
                  name={`comment-visibility-${issue.id}`}
                  className="sr-only"
                  checked={internal === option.value}
                  onChange={() => draft.setExtra({ internal: option.value })}
                />
                {option.label}
              </label>
            ))}
          </div>
          <p className="text-sm text-muted-foreground">
            {internal
              ? "Only people in this project see internal notes. The requester isn't told."
              : `${issue.ticket!.requester.display_name} sees this reply in the help portal and gets a notification.`}
          </p>
        </fieldset>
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
      {restoredNote ? <Alert tone={internal ? "warn" : "info"}>{restoredNote}</Alert> : null}
      {save.error ? <Alert tone="danger">{errorText(save.error)}</Alert> : null}
      <div>
        <Button type="submit" disabled={save.isPending || !draft.text.trim()}>
          {save.isPending ? "Posting…" : !isTicket ? "Comment" : internal ? "Add internal note" : "Send reply"}
        </Button>
      </div>
    </form>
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
  const [confirmDelete, setConfirmDelete] = useState(false);
  const edit = useMutation({
    mutationFn: (body: string) => apiPatch<Comment>(`/comments/${comment.id}`, { body_md: body }),
    onSuccess: () => {
      draft.clear();
      draft.reset(null);
      onChanged();
    },
  });
  const remove = useMutation({ mutationFn: () => apiDelete(`/comments/${comment.id}`), onSuccess: onChanged });
  const name = comment.author?.display_name ?? "Someone";

  if (comment.deleted_at) {
    return (
      <li className="text-sm text-muted-foreground">
        Comment deleted by {comment.deleted_by?.display_name ?? "someone"} on {formatDate(comment.deleted_at)}.
      </li>
    );
  }
  return (
    <li className={cn("flex gap-3", comment.is_internal && "rounded-lg border-l-4 border-amber-400 bg-amber-50/60 py-2 pl-2 pr-2 dark:bg-amber-950/40")}>
      <Avatar name={name} className="mt-0.5 h-8 w-8 text-xs" />
      <div className="flex min-w-0 flex-1 flex-col gap-1">
        <div className="flex flex-wrap items-baseline gap-x-2 text-sm">
          <strong>{name}</strong>
          <time dateTime={comment.created_at} title={formatDateTime(comment.created_at)} className="text-xs text-muted-foreground">
            {relativeTime(comment.created_at)}
          </time>
          {comment.edited_at ? <span className="text-xs text-muted-foreground">(edited)</span> : null}
          {comment.is_internal ? (
            <Badge tone="warn" title="Only people in this project see this">
              Internal note
            </Badge>
          ) : null}
        </div>
        {draft.value !== null ? (
          <div className="flex flex-col gap-2">
            <MarkdownEditor label="Edit comment" value={draft.value} onChange={draft.setValue} people={people} onUpload={uploader} rows={4} autoFocus />
            {edit.error ? <Alert tone="danger">{errorText(edit.error)}</Alert> : null}
            <div className="flex gap-2">
              <Button size="sm" disabled={edit.isPending} onClick={() => edit.mutate(draft.value ?? "")}>
                Save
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
            </div>
          </div>
        ) : (
          <Markdown html={comment.body_html} className="text-sm" />
        )}
        {canWrite && draft.value === null && (comment.can_edit || comment.can_delete) ? (
          <div className="flex gap-1">
            {comment.can_edit ? (
              <Button size="sm" variant="link" className="text-xs" onClick={() => draft.setValue(comment.body_md ?? "")}>
                Edit
              </Button>
            ) : null}
            {comment.can_delete ? (
              confirmDelete ? (
                <span className="flex items-center gap-2 text-xs">
                  Delete this comment?
                  <Button size="sm" variant="link" className="text-xs text-danger" onClick={() => remove.mutate()}>
                    Yes, delete
                  </Button>
                  <Button size="sm" variant="link" className="text-xs" onClick={() => setConfirmDelete(false)}>
                    No
                  </Button>
                </span>
              ) : (
                <Button size="sm" variant="link" className="text-xs" onClick={() => setConfirmDelete(true)}>
                  Delete
                </Button>
              )
            ) : null}
          </div>
        ) : null}
        {remove.error ? <Alert tone="danger">{errorText(remove.error)}</Alert> : null}
      </div>
    </li>
  );
}
