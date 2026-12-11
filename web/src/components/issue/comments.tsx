"use client";

import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";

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
import { apiDelete, apiGet, apiPatch, apiPost, errorText } from "@/lib/api";
import { useDraft } from "@/lib/drafts";
import { formatDate, formatDateTime, relativeTime } from "@/lib/format";
import { notify } from "@/lib/notify";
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
  const draft = useDraft<string>(me.user.id, `issue:${issue.id}:comment`, "");
  const uploader = useUploader(issue.project.key);
  // On a help-desk ticket the agent chooses who sees the comment: the requester, or the team only.
  const isTicket = !!issue.ticket;
  const [internal, setInternal] = useState(false);
  const save = useMutation({
    mutationFn: () =>
      apiPost<Comment>(`/issues/${issue.key}/comments`, isTicket ? { body_md: draft.value, is_internal: internal } : { body_md: draft.value }),
    onSuccess: () => {
      draft.clear();
      draft.reset("");
      onSaved();
      notify.success(!isTicket ? "Comment added." : internal ? "Internal note added." : "Reply sent.");
    },
  });
  const label = !isTicket ? "Add a comment" : internal ? "Add an internal note" : `Reply to ${issue.ticket!.requester.display_name}`;
  return (
    <form
      className={cn("flex flex-col gap-2", isTicket && internal && "rounded-lg border border-warning/60 bg-warning/10 p-3")}
      onSubmit={(e) => {
        e.preventDefault();
        save.mutate();
      }}
    >
      {isTicket ? (
        <fieldset className="flex flex-col gap-1.5">
          <legend className="sr-only">Who sees this</legend>
          <div className="inline-flex self-start rounded-md border bg-card p-0.5 shadow-xs">
            {[
              { value: false, label: "Reply to requester" },
              { value: true, label: "Internal note" },
            ].map((option) => (
              <label
                key={option.label}
                className={cn(
                  "cursor-pointer rounded-sm px-3 py-1.5 text-sm has-[:focus-visible]:ring-[3px] has-[:focus-visible]:ring-ring/50",
                  internal === option.value ? "bg-selected font-medium text-selected-foreground" : "text-muted-foreground hover:text-foreground",
                )}
              >
                <input
                  type="radio"
                  name={`comment-visibility-${issue.id}`}
                  className="sr-only"
                  checked={internal === option.value}
                  onChange={() => setInternal(option.value)}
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
        value={draft.value}
        onChange={draft.setValue}
        people={people}
        onUpload={uploader}
        rows={4}
        placeholder={isTicket && !internal ? "Write a reply to the requester." : "Add a comment. Type @ to mention someone."}
      />
      {save.error ? <Alert variant="destructive">{errorText(save.error)}</Alert> : null}
      <FormActions className="sm:justify-start">
        <Button type="submit" disabled={save.isPending || !draft.value.trim()}>
          {save.isPending ? "Posting…" : !isTicket ? "Comment" : internal ? "Add internal note" : "Send reply"}
        </Button>
      </FormActions>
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
