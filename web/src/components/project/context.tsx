"use client";

import { useQuery } from "@tanstack/react-query";
import { useParams } from "next/navigation";
import { createContext, useContext, type ReactNode } from "react";

import { NavTabs } from "@/components/nav-tabs";
import { Breadcrumbs, ErrorState } from "@/components/page";
import { ProjectAvatar } from "@/components/project/avatar";
import { Progress } from "@/components/project/planning";
import { useMe } from "@/components/session";
import { Alert } from "@/components/ui/alert";
import { Badge } from "@/components/ui/badge";
import { Skeleton } from "@/components/ui/skeleton";
import { apiGet } from "@/lib/api";
import type { ModuleKey, Project } from "@/lib/types";

type ProjectContextValue = {
  project: Project;
  canWrite: boolean;
  isAdmin: boolean;
};

const ProjectContext = createContext<ProjectContextValue | null>(null);

export function useProject(): ProjectContextValue {
  const value = useContext(ProjectContext);
  if (!value) throw new Error("useProject outside ProjectFrame");
  return value;
}

export function useProjectKey(): string {
  const params = useParams<{ key: string }>();
  return decodeURIComponent(params.key).toUpperCase();
}

export function projectQueryKey(key: string) {
  return ["project", key] as const;
}

type Tab = { href: string; label: string; exact?: boolean; show?: (p: Project) => boolean };

/** Tabs a project admin can switch off in Settings, with the name shown to people. */
export const MODULE_LABEL: Record<ModuleKey, string> = {
  dashboard: "Dashboard",
  tasks: "Tasks",
  list: "List",
  gantt: "Gantt",
  calendar: "Calendar",
  bugs: "Bugs",
  timesheet: "Time",
  documents: "Documents",
  pages: "Pages",
  meetings: "Meetings",
};

function tabs(key: string, meetings: boolean): Tab[] {
  const on = (name: ModuleKey) => (p: Project) => p.modules?.[name] !== false;
  return [
    { href: `/p/${key}/dashboard`, label: "Dashboard", show: on("dashboard") },
    { href: `/p/${key}/queue`, label: "Queue", show: (p) => !!p.service_desk_enabled },
    { href: `/p/${key}/tasks`, label: "Tasks", show: on("tasks") },
    { href: `/p/${key}`, label: "Board", exact: true },
    { href: `/p/${key}/list`, label: "List", show: on("list") },
    { href: `/p/${key}/gantt`, label: "Gantt", show: on("gantt") },
    { href: `/p/${key}/calendar`, label: "Calendar", show: on("calendar") },
    { href: `/p/${key}/bugs`, label: "Bugs", show: on("bugs") },
    { href: `/p/${key}/sprints`, label: "Sprints", show: (p) => p.sprints_enabled },
    { href: `/p/${key}/time`, label: "Time", show: on("timesheet") },
    { href: `/p/${key}/documents`, label: "Documents", show: on("documents") },
    { href: `/p/${key}/pages`, label: "Pages", show: on("pages") },
    // Only for people a Planwise admin has named for Meetings and AI.
    { href: `/p/${key}/meetings`, label: "Meetings", show: (p) => meetings && on("meetings")(p) },
    { href: `/p/${key}/about`, label: "About" },
    { href: `/p/${key}/settings`, label: "Settings", show: (p) => p.role === "admin" },
  ];
}

/** The header and tab bar while the project loads: the same height, so the page does not jump. */
function ProjectFrameSkeleton() {
  return (
    <div role="status" aria-busy="true" className="mb-4 flex flex-col gap-3">
      <span className="sr-only">Loading the project</span>
      <div className="flex items-center gap-3">
        <Skeleton className="size-9 rounded-md" />
        <div className="flex flex-col gap-1.5">
          <Skeleton className="h-3.5 w-28" />
          <Skeleton className="h-6 w-52" />
        </div>
      </div>
      <div className="flex gap-4 border-b pb-2.5 pt-1.5">
        {["w-20", "w-12", "w-12", "w-10", "w-12", "w-16"].map((width, i) => (
          <Skeleton key={i} className={`h-4 ${width}`} />
        ))}
      </div>
    </div>
  );
}

/**
 * Everything under /p/KEY: the project's name, what you may do in it, how far along it is,
 * and its tabs. The tabs are real links (NavTabs), so each view has its own address.
 */
export function ProjectFrame({ children }: { children: ReactNode }) {
  const key = useProjectKey();
  const me = useMe();
  const query = useQuery({
    queryKey: projectQueryKey(key),
    queryFn: () => apiGet<Project>(`/projects/${encodeURIComponent(key)}`),
  });

  if (query.isPending) return <ProjectFrameSkeleton />;
  if (query.error) {
    return <ErrorState error={query.error} what={`the project ${key}`} onRetry={() => void query.refetch()} back={{ href: "/projects", label: "See projects" }} />;
  }
  const project = query.data;
  const canWrite = !project.is_archived && (project.role === "member" || project.role === "admin");
  const visibleTabs = tabs(project.key, me.ai.access).filter((tab) => !tab.show || tab.show(project));

  return (
    <ProjectContext.Provider value={{ project, canWrite, isAdmin: project.role === "admin" }}>
      <div data-slot="project-header" className="mb-4 flex flex-col gap-3">
        <div className="flex flex-wrap items-center gap-x-3 gap-y-2">
          <ProjectAvatar projectKey={project.key} className="size-9 rounded-md text-base" />
          <div className="flex min-w-0 flex-col gap-0.5">
            <Breadcrumbs
              className="[&_ol]:text-xs"
              items={[{ label: "Projects", href: "/projects" }, { label: <span className="font-mono">{project.key}</span> }]}
            />
            <h1 className="text-xl leading-tight font-bold tracking-tight">{project.name}</h1>
          </div>
          <div className="flex flex-wrap items-center gap-1.5">
            {project.role === "viewer" ? <Badge>View only</Badge> : null}
            {project.is_archived ? <Badge variant="warning">Archived</Badge> : null}
            {project.is_strict ? <Badge variant="warning">Strict dates</Badge> : null}
          </div>
          {project.task_count ? (
            <span className="ml-auto flex items-center gap-2 text-sm text-muted-foreground">
              <Progress percent={project.percent_complete ?? 0} label={false} className="[&>span]:w-28" />
              <span className="tabular-nums">{project.percent_complete ?? 0}% complete</span>
            </span>
          ) : null}
        </div>
        {project.is_archived ? (
          <Alert variant="warning">
            This project is archived. You can read everything, but nothing can be changed
            {project.role === "admin" ? " until you unarchive it in Settings." : "."}
          </Alert>
        ) : null}
        <NavTabs label="Project" tabs={visibleTabs.map(({ href, label, exact }) => ({ href, label, exact }))} />
      </div>
      {children}
    </ProjectContext.Provider>
  );
}
