import type { ReactNode } from "react";

export default function AuthLayout({ children }: { children: ReactNode }) {
  return (
    <main className="flex min-h-dvh flex-col items-center justify-center gap-6 px-4 py-10">
      <div className="text-2xl font-bold tracking-tight">Planwise</div>
      <div className="w-full max-w-sm">{children}</div>
    </main>
  );
}
