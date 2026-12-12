"use client";

import { useQuery } from "@tanstack/react-query";
import { useState } from "react";

import { IssueLink } from "@/components/issue/bits";
import { EmptyState, ErrorState, Loading } from "@/components/page";
import { useProject } from "@/components/project/context";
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
  if (documents.isPending) return <Loading />;
  if (documents.error) return <ErrorState error={documents.error} />;
  if (!documents.data.length) {
    return <EmptyState title="No documents yet">Files attached to a task or a comment are listed here. Open a task and use Attach files.</EmptyState>;
  }
  const cut = cutNote(documents.data.length, CAPS.documents, "files", "Older files are on their tasks.");
  const query = text.trim().toLowerCase();
  const shown = documents.data.filter((d) => !query || d.filename.toLowerCase().includes(query) || d.issue.title.toLowerCase().includes(query));
  return (
    <div className="flex flex-col gap-3">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <p className="text-sm text-muted-foreground">
          {documents.data.length} file{documents.data.length === 1 ? "" : "s"} attached to tasks in this project.
          {cut ? ` ${cut}` : ""}
        </p>
        <Input aria-label="Find a document" placeholder="Find by file or task name" value={text} onChange={(e) => setText(e.target.value)} className="w-64" />
      </div>
      <div className="overflow-x-auto rounded-lg border bg-card">
        <table className="w-full text-left text-sm">
          <thead className="bg-muted/50 text-muted-foreground">
            <tr>
              <th scope="col" className="px-3 py-2 font-medium">File</th>
              <th scope="col" className="px-3 py-2 font-medium">Task</th>
              <th scope="col" className="px-3 py-2 font-medium">Added by</th>
              <th scope="col" className="px-3 py-2 font-medium">Added</th>
              <th scope="col" className="px-3 py-2 text-right font-medium">Size</th>
            </tr>
          </thead>
          <tbody>
            {shown.map((doc) => (
              <tr key={doc.id} className="border-t hover:bg-accent/50">
                <td className="px-3 py-2">
                  <a href={doc.url} className="font-medium hover:underline" target="_blank" rel="noreferrer">
                    {doc.is_image ? "🖼" : "📄"} {doc.filename}
                  </a>
                </td>
                <td className="px-3 py-2">
                  <IssueLink issueKey={doc.issue.key} className="font-mono text-muted-foreground" />{" "}
                  <IssueLink issueKey={doc.issue.key}>{doc.issue.title}</IssueLink>
                </td>
                <td className="px-3 py-2">{doc.uploaded_by?.display_name ?? ""}</td>
                <td className="px-3 py-2 whitespace-nowrap text-muted-foreground">{formatDate(doc.created_at)}</td>
                <td className="px-3 py-2 text-right tabular-nums text-muted-foreground">{size(doc.size_bytes)}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
      {shown.length === 0 ? <p className="text-sm text-muted-foreground">No file matches.</p> : null}
    </div>
  );
}
