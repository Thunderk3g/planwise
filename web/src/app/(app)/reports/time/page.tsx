"use client";

import { useUrlFilters } from "@/components/issue/filters";
import { ReportFrame } from "@/components/report";

import { ProjectSelect } from "../project-select";

export default function TimeReportPage() {
  const { values, set } = useUrlFilters(["project"]);
  return (
    <ReportFrame
      title="Time by person"
      path="/reports/time"
      params={{ project: values.project }}
      controls={<ProjectSelect value={values.project} onChange={(project) => set({ project })} none="All projects" />}
    />
  );
}
