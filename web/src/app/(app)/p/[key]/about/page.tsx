"use client";

import { useQuery } from "@tanstack/react-query";

import { ErrorState, ListSkeleton } from "@/components/page";
import { useProject } from "@/components/project/context";
import { Badge } from "@/components/ui/badge";
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from "@/components/ui/card";
import { UserAvatar } from "@/components/user-avatar";
import { apiGet } from "@/lib/api";
import type { Member } from "@/lib/types";

export default function ProjectAbout() {
  const { project } = useProject();
  const members = useQuery({
    queryKey: ["project", project.key, "members"],
    queryFn: () => apiGet<Member[]>(`/projects/${project.key}/members`),
  });
  return (
    <div className="grid items-start gap-4 md:grid-cols-2">
      <Card>
        <CardHeader>
          <CardTitle>About</CardTitle>
          <CardDescription>What this project is for.</CardDescription>
        </CardHeader>
        <CardContent>
          {project.description ? (
            <p className="text-sm break-words whitespace-pre-wrap">{project.description}</p>
          ) : (
            <p className="text-sm text-muted-foreground">
              No description yet.{project.role === "admin" ? " You can write one in Settings." : " A project admin can write one in Settings."}
            </p>
          )}
        </CardContent>
      </Card>
      <Card>
        <CardHeader>
          <CardTitle>Members</CardTitle>
          <CardDescription>
            {members.data
              ? `${members.data.length} ${members.data.length === 1 ? "person works" : "people work"} in this project.`
              : "The people who work in this project."}
          </CardDescription>
        </CardHeader>
        <CardContent>
          {members.isPending ? (
            <ListSkeleton rows={4} className="border-0" />
          ) : members.error ? (
            <ErrorState error={members.error} onRetry={() => void members.refetch()} />
          ) : (
            <ul className="flex flex-col divide-y">
              {members.data.map((m) => (
                <li key={m.user.id} className="flex items-center justify-between gap-3 py-2 text-sm first:pt-0 last:pb-0">
                  <span className="flex min-w-0 items-center gap-2.5">
                    <UserAvatar name={m.user.display_name} />
                    <span className="truncate">{m.user.display_name}</span>
                  </span>
                  <Badge>
                    {m.role === "admin" ? "Project admin" : m.role === "member" ? "Member" : "View only"}
                  </Badge>
                </li>
              ))}
            </ul>
          )}
        </CardContent>
      </Card>
    </div>
  );
}
