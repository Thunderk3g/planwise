"use client";

import { useQuery } from "@tanstack/react-query";

import { Field } from "@/components/form";
import { NativeSelect } from "@/components/ui/native-select";
import { apiGet } from "@/lib/api";
import type { Project } from "@/lib/types";

/** The projects the signed-in person can see, archived ones included. */
export function ProjectSelect({ value, onChange, none }: { value: string; onChange: (key: string) => void; none: string }) {
  const projects = useQuery({
    queryKey: ["projects", { archived: true }],
    queryFn: () => apiGet<Project[]>("/projects?include_archived=true"),
  });
  return (
    <Field compact label="Project" className="w-full sm:w-56">
      {(props) => (
        <NativeSelect {...props} value={value} onChange={(e) => onChange(e.target.value)}>
          <option value="">{none}</option>
          {(projects.data ?? []).map((project) => (
            <option key={project.id} value={project.key}>
              {project.name}
              {project.is_archived ? " (archived)" : ""}
            </option>
          ))}
        </NativeSelect>
      )}
    </Field>
  );
}
