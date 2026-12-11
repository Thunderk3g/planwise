"use client";

import { useQuery } from "@tanstack/react-query";

import { FilterSelect, useUrlFilters } from "@/components/issue/filters";
import { ReportFrame } from "@/components/report";
import { apiGet } from "@/lib/api";
import type { DirectoryUser } from "@/lib/types";

import { ProjectSelect } from "../project-select";

/** Hours by person and project, and every entry: who worked on which task, how long, and when. */
export default function TimeReportPage() {
  const { values, set } = useUrlFilters(["project", "person"]);
  const people = useQuery({ queryKey: ["users", ""], queryFn: () => apiGet<DirectoryUser[]>("/users") });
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
            {(people.data ?? []).map((person) => (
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
