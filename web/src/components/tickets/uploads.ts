"use client";

/** Help portal uploads: the same raw-body upload as project uploads, to the desk's route. */
import { useCallback } from "react";

import { sendUpload, type Uploaded } from "@/components/issue/uploads";

export function uploadToDesk(deskKey: string, file: File, onProgress?: (fraction: number) => void): Promise<Uploaded> {
  return sendUpload<Uploaded>(`/api/v1/portal/desks/${encodeURIComponent(deskKey)}/uploads`, file, onProgress);
}

/** For the Markdown editor in the portal: upload files to the desk and return the Markdown to insert. */
export function useDeskUploader(deskKey: string) {
  return useCallback(
    async (files: File[]) => {
      const snippets: string[] = [];
      for (const file of files) snippets.push((await uploadToDesk(deskKey, file)).markdown);
      return snippets;
    },
    [deskKey],
  );
}
