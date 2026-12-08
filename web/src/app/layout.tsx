import "@fontsource-variable/inter";
import "@fontsource-variable/noto-sans-mono";
import "@fontsource-variable/noto-sans-devanagari";
import "./globals.css";

import type { Metadata, Viewport } from "next";
import { connection } from "next/server";
import type { ReactNode } from "react";

import { Providers } from "./providers";

export const metadata: Metadata = {
  title: "Planwise",
  description: "Your team's work tracker",
  authors: [{ name: "Wisp-tech" }],
  creator: "Wisp-tech",
  publisher: "Wisp-tech",
  robots: { index: false, follow: false },
};

export const viewport: Viewport = {
  width: "device-width",
  initialScale: 1,
};

export default async function RootLayout({ children }: { children: ReactNode }) {
  // Render per request, so every page gets its own CSP nonce.
  await connection();
  return (
    <html lang="en">
      <body className="min-h-dvh antialiased">
        <Providers>{children}</Providers>
      </body>
    </html>
  );
}
