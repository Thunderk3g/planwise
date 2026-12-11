"use client";

import { useQuery } from "@tanstack/react-query";
import Link from "next/link";
import { useParams, usePathname } from "next/navigation";
import { createContext, useContext, type ReactNode } from "react";

import { ErrorState, Loading } from "@/components/page";
import { ProjectAvatar } from "@/components/project/avatar";
import { Progress } from "@/components/project/planning";
import { useMe } from "@/components/session";
import { Alert } from "@/components/ui/alert";
import { Badge } from "@/components/ui/badge";
import { apiGet } from "@/lib/api";
import type { ModuleKey, Project } from "@/lib/types";
import { cn } from "@/lib/utils";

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

type Tab = { href: string; label: string; show?: (p: Project) => boolean };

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
    { href: `/p/${key}`, label: "Board" },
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

export function ProjectFrame({ children }: { children: ReactNode }) {
  const key = useProjectKey();
  const pathname = usePathname();
  const me = useMe();
  const query = useQuery({
    queryKey: projectQueryKey(key),
    queryFn: () => apiGet<Project>(`/projects/${encodeURIComponent(key)}`),
  });

  if (query.isPending) return <Loading />;
  if (query.error) return <ErrorState error={query.error} what={`the project ${key}`} />;
  const project = query.data;
  const canWrite = !project.is_archived && (project.role === "member" || project.role === "admin");
  const visibleTabs = tabs(project.key, me.ai.access).filter((tab) => !tab.show || tab.show(project));

  return (
    <ProjectContext.Provider value={{ project, canWrite, isAdmin: project.role === "admin" }}>
      <div className="mb-4 flex flex-col gap-3">
        <div className="flex flex-wrap items-center gap-2">
          <ProjectAvatar projectKey={project.key} className="size-8 text-base" />
          <div className="min-w-0">
            <p className="text-xs text-muted-foreground">
              <Link href="/projects" className="hover:underline">
                Projects
              </Link>{" "}
              / <span className="font-mono">{project.key}</span>
            </p>
            <h1 className="text-xl font-semibold leading-tight tracking-tight">{project.name}</h1>
          </div>
          {project.role === "viewer" ? <Badge>View only</Badge> : null}
          {project.is_strict ? <Badge tone="warn">Strict dates</Badge> : null}
          {project.task_count ? (
            <span className="ml-auto flex items-center gap-2 text-sm text-muted-foreground">
              <Progress percent={project.percent_complete ?? 0} label={false} className="[&>span]:w-28" />
              <span className="tabular-nums">{project.percent_complete ?? 0}% complete</span>
            </span>
          ) : null}
        </div>
        {project.is_archived ? (
          <Alert tone="warn">
            This project is archived. You can read everything, but nothing can be changed
            {project.role === "admin" ? " until you unarchive it in Settings." : "."}
          </Alert>
        ) : null}
        <nav aria-label="Project" className="-mx-1 flex gap-0.5 overflow-x-auto border-b [scrollbar-width:thin] sm:gap-1">
          {visibleTabs.map((tab) => {
            const active =
              tab.href === `/p/${project.key}` ? pathname === tab.href : pathname.startsWith(tab.href);
            return (
              <Link
                key={tab.href}
                href={tab.href}
                aria-current={active ? "page" : undefined}
                className={cn(
                  "-mb-px whitespace-nowrap border-b-2 border-transparent px-2.5 py-2 text-sm sm:px-3 text-muted-foreground hover:border-input hover:text-foreground",
                  active && "border-primary font-medium text-primary hover:border-primary hover:text-primary",
                )}
              >
                {tab.label}
              </Link>
            );
          })}
        </nav>
      </div>
      {children}
    </ProjectContext.Provider>
  );
}
