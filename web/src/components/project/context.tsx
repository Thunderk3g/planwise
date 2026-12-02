"use client";

import { useQuery } from "@tanstack/react-query";
import Link from "next/link";
import { useParams, usePathname } from "next/navigation";
import { createContext, useContext, type ReactNode } from "react";

import { ErrorState, Loading } from "@/components/page";
import { Alert } from "@/components/ui/alert";
import { Badge } from "@/components/ui/badge";
import { apiGet } from "@/lib/api";
import type { Project } from "@/lib/types";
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

function tabs(key: string): Tab[] {
  return [
    { href: `/p/${key}`, label: "Board" },
    { href: `/p/${key}/list`, label: "List" },
    { href: `/p/${key}/calendar`, label: "Calendar" },
    { href: `/p/${key}/sprints`, label: "Sprints", show: (p) => p.sprints_enabled },
    { href: `/p/${key}/dashboard`, label: "Dashboard" },
    { href: `/p/${key}/about`, label: "About" },
    { href: `/p/${key}/settings`, label: "Settings", show: (p) => p.role === "admin" },
  ];
}

export function ProjectFrame({ children }: { children: ReactNode }) {
  const key = useProjectKey();
  const pathname = usePathname();
  const query = useQuery({
    queryKey: projectQueryKey(key),
    queryFn: () => apiGet<Project>(`/projects/${encodeURIComponent(key)}`),
  });

  if (query.isPending) return <Loading />;
  if (query.error) return <ErrorState error={query.error} what={`the project ${key}`} />;
  const project = query.data;
  const canWrite = !project.is_archived && (project.role === "member" || project.role === "admin");
  const visibleTabs = tabs(project.key).filter((tab) => !tab.show || tab.show(project));

  return (
    <ProjectContext.Provider value={{ project, canWrite, isAdmin: project.role === "admin" }}>
      <div className="mb-4 flex flex-col gap-3">
        <div className="flex flex-wrap items-center gap-2">
          <span className="font-mono text-sm text-muted-foreground">{project.key}</span>
          <h1 className="text-2xl font-bold tracking-tight">{project.name}</h1>
          {project.role === "viewer" ? <Badge>View only</Badge> : null}
        </div>
        {project.is_archived ? (
          <Alert tone="warn">
            This project is archived. You can read everything, but nothing can be changed
            {project.role === "admin" ? " until you unarchive it in Settings." : "."}
          </Alert>
        ) : null}
        <nav aria-label="Project" className="-mx-1 flex gap-1 overflow-x-auto border-b">
          {visibleTabs.map((tab) => {
            const active =
              tab.href === `/p/${project.key}` ? pathname === tab.href : pathname.startsWith(tab.href);
            return (
              <Link
                key={tab.href}
                href={tab.href}
                aria-current={active ? "page" : undefined}
                className={cn(
                  "whitespace-nowrap border-b-2 border-transparent px-3 py-2 text-sm text-muted-foreground hover:text-foreground",
                  active && "border-primary font-medium text-foreground",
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
