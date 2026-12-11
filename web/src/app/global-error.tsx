"use client";

/**
 * The last resort: the root layout itself failed. This replaces the whole document, so it
 * brings its own <html> and <body> and uses no component that could fail the same way.
 */
import "./globals.css";

import { useEffect } from "react";

export default function GlobalError({ error, retry }: { error: unknown; retry: () => void }) {
  useEffect(() => {
    console.error(error);
  }, [error]);
  return (
    <html lang="en">
      <body className="min-h-dvh antialiased">
        <title>Planwise</title>
        <main className="mx-auto flex min-h-dvh max-w-xl flex-col justify-center gap-4 p-6">
          <h1 className="text-xl font-bold">Planwise could not be shown</h1>
          <p>
            Something went wrong while loading Planwise. Your unsaved text is kept in this browser. Try again, or reload
            the page.
          </p>
          <div className="flex flex-wrap gap-3">
            <button type="button" className="rounded-md border px-3.5 py-2 text-sm font-medium" onClick={() => retry()}>
              Try again
            </button>
            {/* A plain link on purpose: a full page load is the way out when the app itself failed. */}
            {/* eslint-disable-next-line @next/next/no-html-link-for-pages */}
            <a href="/" className="rounded-md border px-3.5 py-2 text-sm font-medium">
              Go to Home
            </a>
          </div>
        </main>
      </body>
    </html>
  );
}
