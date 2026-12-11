"use client";

/**
 * Uploads (architecture.md 4.4): checked in the browser first (type and 25 MB), then sent as a
 * raw body with a progress callback. The server checks everything again.
 */
import { useCallback } from "react";

import { ApiError, csrfToken, reportSignedOut } from "@/lib/api";

export const MAX_UPLOAD_BYTES = 25 * 1024 * 1024;
export const ACCEPT =
  "image/png,image/jpeg,image/gif,image/webp,application/pdf,text/plain,text/csv,.txt,.csv,.docx,.xlsx,.pptx,.odt,.ods";
const ALLOWED_EXTENSIONS = ["png", "jpg", "jpeg", "gif", "webp", "pdf", "txt", "csv", "docx", "xlsx", "pptx", "odt", "ods"];

export type Uploaded = {
  id: string;
  filename: string;
  mime_type: string;
  size_bytes: number;
  is_image: boolean;
  markdown: string;
  url: string;
};

export function checkFile(file: File): string | null {
  const extension = file.name.split(".").pop()?.toLowerCase() ?? "";
  if (!ALLOWED_EXTENSIONS.includes(extension) && !file.type.startsWith("image/")) {
    return `${file.name}: Planwise accepts images, PDF, text, CSV, Word, Excel, PowerPoint and OpenDocument files.`;
  }
  if (file.size > MAX_UPLOAD_BYTES) return `${file.name} is larger than 25 MB.`;
  if (file.size === 0) return `${file.name} is empty.`;
  return null;
}

export function formatSize(bytes: number): string {
  if (bytes < 1024) return `${bytes} B`;
  if (bytes < 1024 * 1024) return `${Math.round(bytes / 1024)} KB`;
  return `${(bytes / 1024 / 1024).toFixed(1)} MB`;
}

export function uploadFile(projectKey: string, file: File, onProgress?: (fraction: number) => void): Promise<Uploaded> {
  return sendUpload<Uploaded>(`/api/v1/projects/${encodeURIComponent(projectKey)}/uploads`, file, onProgress);
}

/** Sends one file as a raw body to an upload route and resolves with its 201 response body. */
export function sendUpload<T>(url: string, file: File, onProgress?: (fraction: number) => void): Promise<T> {
  const problem = checkFile(file);
  if (problem) return Promise.reject(new ApiError("unsupported_file_type", problem, 415, null));
  return new Promise((resolve, reject) => {
    const xhr = new XMLHttpRequest();
    xhr.open("POST", url);
    xhr.setRequestHeader("Accept", "application/json");
    xhr.setRequestHeader("Content-Type", "application/octet-stream");
    xhr.setRequestHeader("X-Filename", encodeURIComponent(file.name));
    const token = csrfToken();
    if (token) xhr.setRequestHeader("X-CSRF-Token", token);
    xhr.upload.onprogress = (event) => {
      if (event.lengthComputable && onProgress) onProgress(event.loaded / event.total);
    };
    xhr.onload = () => {
      let body: { error?: { code: string; message: string; request_id?: string } } = {};
      try {
        body = JSON.parse(xhr.responseText);
      } catch {
        // Not JSON (for example Caddy's 413 page).
      }
      if (xhr.status === 201) {
        resolve(body as T);
        return;
      }
      const error = body.error
        ? new ApiError(body.error.code, body.error.message, xhr.status, body.error.request_id ?? null)
        : new ApiError(
            xhr.status === 413 ? "payload_too_large" : "unavailable",
            xhr.status === 413 ? "That file is larger than 25 MB." : "The upload didn't work. Try again in a minute.",
            xhr.status,
            xhr.getResponseHeader("x-request-id"),
          );
      if (xhr.status === 401) reportSignedOut(error);
      reject(error);
    };
    xhr.onerror = () => reject(new ApiError("network", "Can't reach Planwise. Check your connection and try again.", 0, null));
    xhr.send(file);
  });
}

/** For the Markdown editor: upload files one by one and return the Markdown to insert. */
export function useUploader(projectKey: string) {
  return useCallback(
    async (files: File[]) => {
      const snippets: string[] = [];
      for (const file of files) snippets.push((await uploadFile(projectKey, file)).markdown);
      return snippets;
    },
    [projectKey],
  );
}
