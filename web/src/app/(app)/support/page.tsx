"use client";

/** Support: tickets by client, the SLA report and the time report (docs/support-operations.md 5-7). */
import Link from "next/link";
import { useSearchParams } from "next/navigation";
import type { ReactNode } from "react";

import { PageHeader } from "@/components/page";
import { OverviewTab } from "@/components/support/overview";
import { SlaReportTab } from "@/components/support/sla-report";
import { TimeReportTab } from "@/components/support/time-report";
import { cn } from "@/lib/utils";

const TABS: { id: string; label: string; render: () => ReactNode }[] = [
  { id: "overview", label: "Overview", render: () => <OverviewTab /> },
  { id: "sla", label: "SLA report", render: () => <SlaReportTab /> },
  { id: "time", label: "Time report", render: () => <TimeReportTab /> },
];

export default function SupportPage() {
  const params = useSearchParams();
  const current = TABS.find((tab) => tab.id === params.get("tab")) ?? TABS[0];
  return (
    <>
      <PageHeader title="Support" description="Tickets by client, SLA targets that were crossed, and where the team's time goes." />
      <nav aria-label="Support" className="-mx-1 mb-4 flex gap-1 overflow-x-auto border-b">
        {TABS.map((tab) => {
          const active = tab.id === current.id;
          return (
            <Link
              key={tab.id}
              href={tab.id === "overview" ? "/support" : `/support?tab=${tab.id}`}
              aria-current={active ? "page" : undefined}
              className={cn(
                "whitespace-nowrap border-b-2 border-transparent px-3 py-2 text-sm text-muted-foreground hover:text-foreground",
                active && "border-primary font-medium text-foreground",
              )}
            >
              {tab.label}
            </Link>
          );
        })}
      </nav>
      {current.render()}
    </>
  );
}
