"use client";

import { useQuery } from "@tanstack/react-query";
import { FileTextIcon, ImageIcon, PaperclipIcon, SearchIcon } from "lucide-react";
import { useState } from "react";

import { DataTable } from "@/components/data-table";
import { FilterBar } from "@/components/filter-bar";
import { IssueLink } from "@/components/issue/bits";
import { EmptyState, ErrorState, TableSkeleton } from "@/components/page";
import { useProject } from "@/components/project/context";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { apiGet } from "@/lib/api";
import { CAPS, cutNote } from "@/lib/caps";
import { formatDate } from "@/lib/format";
import type { ProjectDocument } from "@/lib/types";

function size(bytes: number) {
  if (bytes < 1024) return `${bytes} B`;
  if (bytes < 1024 * 1024) return `${Math.round(bytes / 1024)} KB`;
  return `${(bytes / 1024 / 1024).toFixed(1)} MB`;
}

/** Every file attached to a task or comment in the project, in one place. */
export default function DocumentsPage() {
  const { project } = useProject();
  const [text, setText] = useState("");
  const documents = useQuery({
    queryKey: ["project", project.key, "documents"],
    queryFn: () => apiGet<ProjectDocument[]>(`/projects/${project.key}/documents`),
  });
  if (documents.isPending) return <TableSkeleton rows={6} columns={5} />;
  if (documents.error) return <ErrorState error={documents.error} onRetry={() => void documents.refetch()} />;
  if (!documents.data.length) {
    return (
      <EmptyState icon={<PaperclipIcon />} title="No documents yet">
        Files attached to a task or a comment are listed here. Open a task and use Attach files.
      </EmptyState>
    );
  }
  const cut = cutNote(documents.data.length, CAPS.documents, "files", "Older files are on their tasks.");
  const query = text.trim().toLowerCase();
  const shown = documents.data.filter((d) => !query || d.filename.toLowerCase().includes(query) || d.issue.title.toLowerCase().includes(query));
  return (
    <div className="flex min-w-0 flex-col">
      <FilterBar label="Search the documents" active={!!query} onClear={() => setText("")} className="justify-between">
        <div className="relative w-full sm:w-72">
          <SearchIcon aria-hidden className="pointer-events-none absolute top-1/2 left-2.5 size-4 -translate-y-1/2 text-muted-foreground" />
          <Input
            type="search"
            aria-label="Find a document"
            placeholder="Find by file or task name"
            value={text}
            onChange={(e) => setText(e.target.value)}
            className="pl-8"
          />
        </div>
        <p className="text-sm text-muted-foreground sm:order-last sm:ml-auto" aria-live="polite">
          {query
            ? `${shown.length} of ${documents.data.length} file${documents.data.length === 1 ? "" : "s"}`
            : `${documents.data.length} file${documents.data.length === 1 ? "" : "s"} attached to tasks in this project.`}
          {cut ? ` ${cut}` : ""}
        </p>
      </FilterBar>
      <DataTable
        caption="Files attached to tasks and comments in this project"
        columns={[
          {
            key: "file",
            header: "File",
            rowHeader: true,
            sortValue: (doc) => doc.filename,
            cell: (doc) => (
              <span className="flex min-w-0 items-start gap-2">
                {doc.is_image ? (
                  <ImageIcon aria-hidden className="mt-0.5 size-4 shrink-0 text-muted-foreground" />
                ) : (
                  <FileTextIcon aria-hidden className="mt-0.5 size-4 shrink-0 text-muted-foreground" />
                )}
                <span className="flex min-w-0 flex-col gap-0.5">
                  <a href={doc.url} className="font-medium break-all hover:underline" target="_blank" rel="noreferrer">
                    {doc.filename}
                  </a>
                  {/* On a phone the other columns are hidden: say here which task and when. */}
                  <span className="text-xs text-muted-foreground md:hidden">
                    <IssueLink issueKey={doc.issue.key} className="font-mono" /> · {formatDate(doc.created_at)} · {size(doc.size_bytes)}
                  </span>
                </span>
              </span>
            ),
          },
          {
            key: "task",
            header: "Task",
            hideBelow: "md",
            sortValue: (doc) => doc.issue.key,
            className: "whitespace-normal",
            cell: (doc) => (
              <>
                <IssueLink issueKey={doc.issue.key} className="font-mono text-xs text-muted-foreground" />{" "}
                <IssueLink issueKey={doc.issue.key}>{doc.issue.title}</IssueLink>
              </>
            ),
          },
          { key: "by", header: "Added by", hideBelow: "lg", sortValue: (doc) => doc.uploaded_by?.display_name ?? null, cell: (doc) => doc.uploaded_by?.display_name ?? "" },
          {
            key: "added",
            header: "Added",
            align: "right",
            hideBelow: "md",
            sortValue: (doc) => doc.created_at,
            cell: (doc) => <span className="whitespace-nowrap text-muted-foreground">{formatDate(doc.created_at)}</span>,
          },
          {
            key: "size",
            header: "Size",
            align: "right",
            hideBelow: "md",
            sortValue: (doc) => doc.size_bytes,
            cell: (doc) => <span className="text-muted-foreground">{size(doc.size_bytes)}</span>,
          },
        ]}
        rows={shown}
        rowKey={(doc) => doc.id}
        empty={
          <EmptyState
            compact
            title="No file matches"
            action={
              <Button variant="outline" onClick={() => setText("")}>
                Clear the search
              </Button>
            }
          >
            Nothing has “{text.trim()}” in its file name or task name.
          </EmptyState>
        }
      />
    </div>
  );
}
