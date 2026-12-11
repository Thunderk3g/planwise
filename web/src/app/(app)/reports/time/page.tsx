"use client";

import { useQuery } from "@tanstack/react-query";

import { Field } from "@/components/form";
import { useUrlFilters } from "@/components/issue/filters";
import { ReportFrame } from "@/components/report";
import { NativeSelect } from "@/components/ui/native-select";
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
      description="Hours logged by person and by project, with every entry."
      path="/reports/time"
      params={{ project: values.project, person: values.person }}
      controls={
        <>
          <ProjectSelect value={values.project} onChange={(project) => set({ project })} none="All projects" />
          <Field compact label="Person" className="w-full sm:w-56">
            {(props) => (
              <NativeSelect {...props} value={values.person} onChange={(e) => set({ person: e.target.value })}>
                <option value="">Everyone</option>
                {(people.data ?? []).map((person) => (
                  <option key={person.id} value={person.id}>
                    {person.display_name}
                  </option>
                ))}
              </NativeSelect>
            )}
          </Field>
        </>
      }
    />
  );
}
