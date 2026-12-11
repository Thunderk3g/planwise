import { CheckIcon } from "lucide-react";
import type { ReactNode } from "react";

import { BuiltBy, PlanIllustration } from "@/components/brand";

const POINTS = [
  "Boards, lists, Gantt and calendar views of the same work",
  "Timesheets with approval, and reports you can download",
  "Runs on your own server, so your data stays with you",
];

/** Sign in, accept an invite, reset a password: the product on the left, the form on the right. */
export default function AuthLayout({ children }: { children: ReactNode }) {
  return (
    <main className="grid min-h-dvh lg:grid-cols-[minmax(0,1.1fr)_minmax(0,1fr)]">
      <section className="relative hidden flex-col justify-between overflow-hidden bg-gradient-to-br from-[#2f9442] via-[#1d6a2f] to-[#06200d] p-10 text-white lg:flex xl:p-14">
        {/* Soft light behind the picture */}
        <div aria-hidden className="pointer-events-none absolute -top-24 -right-24 size-96 rounded-full bg-white/10 blur-3xl" />
        <div aria-hidden className="pointer-events-none absolute -bottom-32 -left-16 size-80 rounded-full bg-[#7fdb8d]/20 blur-3xl" />
        <div className="relative text-2xl font-bold tracking-tight">Planwise</div>
        <div className="relative flex flex-col gap-8">
          <div className="flex max-w-lg flex-col gap-4">
            <h2 className="text-4xl leading-tight font-bold tracking-tight text-balance">Plan it. Track it. Deliver it.</h2>
            <p className="text-lg text-white/85">
              One place for your team&apos;s projects: break the work into phases and tasks, move it across the board, and log
              the time it takes.
            </p>
            <ul className="flex flex-col gap-1.5 text-white/85">
              {POINTS.map((point) => (
                <li key={point} className="flex items-start gap-2">
                  <CheckIcon aria-hidden className="mt-1 size-4 shrink-0" />
                  {point}
                </li>
              ))}
            </ul>
          </div>
          <PlanIllustration className="w-full max-w-md drop-shadow-xl" />
        </div>
        <BuiltBy light className="relative" />
      </section>
      <section className="flex flex-col items-center justify-center gap-6 px-4 py-10">
        <div className="text-center lg:hidden">
          <div className="text-2xl font-bold tracking-tight">Planwise</div>
          <p className="mt-1 text-sm text-muted-foreground">Plan the work in phases, track time, see progress.</p>
        </div>
        <div className="w-full max-w-sm">{children}</div>
        <BuiltBy className="lg:hidden" />
      </section>
    </main>
  );
}
