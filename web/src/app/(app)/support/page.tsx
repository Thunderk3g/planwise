"use client";

/** Support: tickets by client, the SLA report and the time report (docs/support-operations.md 5-7). */
import { useSearchParams } from "next/navigation";
import type { ReactNode } from "react";

import { NavTabs } from "@/components/nav-tabs";
import { PageHeader } from "@/components/page";
import { OverviewTab } from "@/components/support/overview";
import { SlaReportTab } from "@/components/support/sla-report";
import { TimeReportTab } from "@/components/support/time-report";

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
      <PageHeader
        title="Support"
        description="Tickets by client, SLA targets that were crossed, and where the team's time goes."
        className="mb-3 sm:mb-3"
      />
      {/* The tabs are told apart by ?tab=, so each can be bookmarked and shared. */}
      <NavTabs
        label="Support"
        className="mb-4"
        tabs={TABS.map((tab) => ({
          href: tab.id === "overview" ? "/support" : `/support?tab=${tab.id}`,
          label: tab.label,
          current: tab.id === current.id,
        }))}
      />
      {current.render()}
    </>
  );
}
