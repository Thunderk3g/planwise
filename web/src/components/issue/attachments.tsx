"use client";

import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";

import { ACCEPT, formatSize, uploadFile } from "@/components/issue/uploads";
import { useMe } from "@/components/session";
import { Alert } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { apiDelete, apiGet, apiPost, errorText } from "@/lib/api";
import { confirmThen } from "@/lib/confirm";
import type { Attachment, IssueDetail } from "@/lib/types";
import { cn } from "@/lib/utils";

type Progress = { id: number; name: string; fraction: number };

let nextProgressId = 0;

export function Attachments({ issue, canWrite, isAdmin }: { issue: IssueDetail; canWrite: boolean; isAdmin: boolean }) {
  const me = useMe();
  const queryClient = useQueryClient();
  const key = ["attachments", issue.key];
  const list = useQuery({ queryKey: key, queryFn: () => apiGet<Attachment[]>(`/issues/${issue.key}/attachments`) });
  const [progress, setProgress] = useState<Progress[]>([]);
  const [error, setError] = useState<string | null>(null);
  const [dragOver, setDragOver] = useState(false);
  const refresh = () => {
    void queryClient.invalidateQueries({ queryKey: key });
    void queryClient.invalidateQueries({ queryKey: ["history", issue.key] });
  };
  const remove = useMutation({ mutationFn: (id: string) => apiDelete(`/attachments/${id}`), onSuccess: refresh });

  async function upload(files: File[]) {
    setError(null);
    const ids: string[] = [];
    const problems: string[] = [];
    for (const file of files) {
      // Two files may have the same name: each upload has its own row.
      const row = ++nextProgressId;
      setProgress((p) => [...p, { id: row, name: file.name, fraction: 0 }]);
      try {
        const uploaded = await uploadFile(issue.project.key, file, (fraction) =>
          setProgress((p) => p.map((item) => (item.id === row ? { ...item, fraction } : item))),
        );
        ids.push(uploaded.id);
      } catch (err) {
        problems.push(files.length > 1 && !errorText(err).includes(file.name) ? `${file.name}: ${errorText(err)}` : errorText(err));
        setError(problems.join(" "));
      } finally {
        setProgress((p) => p.filter((item) => item.id !== row));
      }
    }
    if (ids.length) {
      try {
        await apiPost(`/issues/${issue.key}/attachments`, { attachment_ids: ids });
      } catch (err) {
        setError([...problems, errorText(err)].join(" "));
      }
      refresh();
    }
  }

  const files = list.data ?? [];
  if (!canWrite && files.length === 0) return null;

  return (
    <section
      aria-labelledby="files-heading"
      className={cn("flex flex-col gap-2 rounded-lg", dragOver && "ring-2 ring-ring")}
      onDragOver={(e) => {
        if (!canWrite) return;
        e.preventDefault();
        setDragOver(true);
      }}
      onDragLeave={() => setDragOver(false)}
      onDrop={(e) => {
        if (!canWrite) return;
        e.preventDefault();
        setDragOver(false);
        void upload(Array.from(e.dataTransfer.files));
      }}
    >
      <div className="flex items-center justify-between">
        <h2 id="files-heading" className="text-lg font-semibold">
          Files {files.length ? <span className="text-sm font-normal text-muted-foreground">({files.length})</span> : null}
        </h2>
        {canWrite ? (
          <label className="inline-flex h-9 cursor-pointer items-center rounded-md bg-muted px-3.5 text-sm font-medium hover:bg-border">
            Attach files
            <input
              type="file"
              multiple
              accept={ACCEPT}
              className="sr-only"
              onChange={(e) => {
                void upload(Array.from(e.target.files ?? []));
                e.target.value = "";
              }}
            />
          </label>
        ) : null}
      </div>
      {error ? <Alert tone="danger">{error}</Alert> : null}
      {progress.map((item) => (
        <div key={item.id} className="flex flex-col gap-1 text-sm" role="status">
          <span>Uploading {item.name}…</span>
          <progress value={item.fraction} max={1} className="h-2 w-full" />
        </div>
      ))}
      {files.length ? (
        <ul className="grid gap-2 sm:grid-cols-2">
          {files.map((file) => (
            <li key={file.id} className="flex items-center gap-3 rounded-md border p-2">
              {file.is_image ? (
                // eslint-disable-next-line @next/next/no-img-element -- served by the API with auth; no Next image optimisation
                <img src={file.url} alt={file.filename} className="h-14 w-14 shrink-0 rounded object-cover" />
              ) : (
                <span aria-hidden className="flex h-14 w-14 shrink-0 items-center justify-center rounded bg-muted text-xs font-semibold uppercase">
                  {file.filename.split(".").pop()}
                </span>
              )}
              <span className="flex min-w-0 flex-1 flex-col text-sm">
                <a href={file.url} download={file.filename} className="truncate font-medium hover:underline">
                  {file.filename}
                </a>
                <span className="text-muted-foreground">
                  {formatSize(file.size_bytes)} · {file.uploaded_by?.display_name}
                </span>
              </span>
              {canWrite && (isAdmin || file.uploaded_by?.id === me.user.id) ? (
                <Button size="sm" variant="ghost" aria-label={`Remove ${file.filename}`} disabled={remove.isPending} onClick={() => confirmThen(`Remove ${file.filename}?`, () => remove.mutate(file.id))}>
                  ✕
                </Button>
              ) : null}
            </li>
          ))}
        </ul>
      ) : canWrite ? (
        <p className="text-sm text-muted-foreground">Drop files here or use Attach files. Up to 25 MB each.</p>
      ) : null}
      {remove.error ? <Alert tone="danger">{errorText(remove.error)}</Alert> : null}
    </section>
  );
}
