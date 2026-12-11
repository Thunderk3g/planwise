"use client";

import { ReportFrame } from "@/components/report";

export default function AllProjectsReportPage() {
  return (
    <ReportFrame
      title="All projects"
      description="Every project you can see: completion, overdue tasks, open bugs and hours."
      path="/reports/projects"
      wide
    />
  );
}
