"use client";

import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { PaperclipIcon, XIcon } from "lucide-react";
import { useRef, useState } from "react";

import { useConfirm } from "@/components/confirm-dialog";
import { ACCEPT, formatSize, uploadFile } from "@/components/issue/uploads";
import { Section } from "@/components/page";
import { useMe } from "@/components/session";
import { Alert } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { Progress as ProgressBar } from "@/components/ui/progress";
import { apiDelete, apiGet, apiPost, errorText } from "@/lib/api";
import { notify } from "@/lib/notify";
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
  const remove = useMutation({
    mutationFn: (id: string) => apiDelete(`/attachments/${id}`),
    onSuccess: () => {
      refresh();
      notify.success("File removed.");
    },
  });
  const confirm = useConfirm();
  const picker = useRef<HTMLInputElement>(null);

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
        refresh();
        return;
      }
      refresh();
      notify.success(ids.length === 1 ? "File attached." : `${ids.length} files attached.`);
    }
  }

  const files = list.data ?? [];
  if (!canWrite && files.length === 0) return null;

  return (
    <Section
      className={cn("rounded-lg", dragOver && "ring-[3px] ring-ring/50 ring-offset-4 ring-offset-background")}
      title={
        <>
          Files
          {files.length ? <span className="text-sm font-normal text-muted-foreground">{files.length}</span> : null}
        </>
      }
      actions={
        canWrite ? (
          <>
            <input
              ref={picker}
              type="file"
              multiple
              accept={ACCEPT}
              hidden
              tabIndex={-1}
              aria-hidden
              onChange={(e) => {
                void upload(Array.from(e.target.files ?? []));
                e.target.value = "";
              }}
            />
            <Button variant="outline" size="sm" onClick={() => picker.current?.click()}>
              <PaperclipIcon aria-hidden />
              Attach files
            </Button>
          </>
        ) : null
      }
    >
      <div
        className="flex flex-col gap-2"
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
        {error ? <Alert variant="destructive">{error}</Alert> : null}
        {progress.map((item) => (
          <div key={item.id} className="flex flex-col gap-1.5 text-sm" role="status">
            <span>Uploading {item.name}…</span>
            <ProgressBar value={Math.round(item.fraction * 100)} aria-label={`Uploading ${item.name}`} />
          </div>
        ))}
        {files.length ? (
          <ul className="grid gap-2 sm:grid-cols-2">
            {files.map((file) => (
              <li key={file.id} className="flex items-center gap-3 rounded-lg border bg-card p-2">
                {file.is_image ? (
                  // eslint-disable-next-line @next/next/no-img-element -- served by the API with auth; no Next image optimisation
                  <img src={file.url} alt={file.filename} className="size-14 shrink-0 rounded-md object-cover" />
                ) : (
                  <span aria-hidden className="flex size-14 shrink-0 items-center justify-center rounded-md bg-muted text-xs font-semibold uppercase">
                    {file.filename.split(".").pop()}
                  </span>
                )}
                <span className="flex min-w-0 flex-1 flex-col text-sm">
                  <a href={file.url} download={file.filename} className="truncate font-medium hover:underline">
                    {file.filename}
                  </a>
                  <span className="truncate text-muted-foreground">
                    {formatSize(file.size_bytes)} · {file.uploaded_by?.display_name}
                  </span>
                </span>
                {canWrite && (isAdmin || file.uploaded_by?.id === me.user.id) ? (
                  <Button
                    size="icon-sm"
                    variant="ghost"
                    aria-label={`Remove ${file.filename}`}
                    title="Remove this file"
                    disabled={remove.isPending}
                    onClick={async () => {
                      const ok = await confirm({
                        title: `Remove ${file.filename}?`,
                        description: "The file is deleted from this item. This cannot be undone.",
                        confirmLabel: "Remove",
                        destructive: true,
                      });
                      if (ok) remove.mutate(file.id);
                    }}
                  >
                    <XIcon aria-hidden />
                  </Button>
                ) : null}
              </li>
            ))}
          </ul>
        ) : canWrite ? (
          <p className="rounded-lg border border-dashed px-3 py-4 text-center text-sm text-muted-foreground">Drop files here or use Attach files. Up to 25 MB each.</p>
        ) : null}
        {remove.error ? <Alert variant="destructive">{errorText(remove.error)}</Alert> : null}
      </div>
    </Section>
  );
}
