"use client";

import { useQuery } from "@tanstack/react-query";

import { FilterSelect } from "@/components/issue/filters";
import { apiGet } from "@/lib/api";
import type { Project } from "@/lib/types";

/** The projects the signed-in person can see, archived ones included. */
export function ProjectSelect({ value, onChange, none }: { value: string; onChange: (key: string) => void; none: string }) {
  const projects = useQuery({
    queryKey: ["projects", { archived: true }],
    queryFn: () => apiGet<Project[]>("/projects?include_archived=true"),
  });
  return (
    <FilterSelect label="Project" value={value} onChange={onChange}>
      <option value="">{none}</option>
      {(projects.data ?? []).map((project) => (
        <option key={project.id} value={project.key}>
          {project.name}
          {project.is_archived ? " (archived)" : ""}
        </option>
      ))}
    </FilterSelect>
  );
}
