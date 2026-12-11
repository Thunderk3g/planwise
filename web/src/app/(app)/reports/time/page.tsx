"use client";

import { FilterSelect, useUrlFilters } from "@/components/issue/filters";
import { ReportFrame } from "@/components/report";
import { useDirectory } from "@/lib/directory";

import { ProjectSelect } from "../project-select";

/** Hours by person and project, and every entry: who worked on which task, how long, and when. */
export default function TimeReportPage() {
  const { values, set } = useUrlFilters(["project", "person"]);
  const people = useDirectory();
  return (
    <ReportFrame
      title="Time by person"
      path="/reports/time"
      params={{ project: values.project, person: values.person }}
      controls={
        <>
          <ProjectSelect value={values.project} onChange={(project) => set({ project })} none="All projects" />
          <FilterSelect label="Person" value={values.person} onChange={(person) => set({ person })}>
            <option value="">Everyone</option>
            {(people.data?.people ?? []).map((person) => (
              <option key={person.id} value={person.id}>
                {person.display_name}
              </option>
            ))}
          </FilterSelect>
        </>
      }
    />
  );
}
