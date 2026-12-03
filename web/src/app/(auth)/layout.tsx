import type { ReactNode } from "react";

export default function AuthLayout({ children }: { children: ReactNode }) {
  return (
    <main className="flex min-h-dvh flex-col items-center justify-center gap-6 px-4 py-10">
      <div className="text-center">
        <div className="text-2xl font-bold tracking-tight">Planwise</div>
        <p className="mt-1 text-sm text-muted-foreground">Plan the work in phases, track time, see progress.</p>
      </div>
      <div className="w-full max-w-sm">{children}</div>
    </main>
  );
}
