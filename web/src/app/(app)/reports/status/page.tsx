"use client";

import { useUrlFilters } from "@/components/issue/filters";
import { ReportFrame } from "@/components/report";

import { ProjectSelect } from "../project-select";

export default function StatusReportPage() {
  const { values, set } = useUrlFilters(["project"]);
  return (
    <ReportFrame
      title="Project status"
      description="One project: how far along it is, what is overdue, open bugs and the hours logged."
      path={values.project ? `/projects/${encodeURIComponent(values.project)}/reports/status` : null}
      waiting="Choose a project to see its status report."
      controls={<ProjectSelect value={values.project} onChange={(project) => set({ project })} none="Choose a project" />}
    />
  );
}
