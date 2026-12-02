"use client";

import { Calendar } from "@/components/calendar";
import { useProject } from "@/components/project/context";

export default function ProjectCalendarPage() {
  const { project } = useProject();
  return <Calendar project={project.key} />;
}
