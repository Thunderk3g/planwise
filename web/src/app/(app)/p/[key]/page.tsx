"use client";

import { useQuery } from "@tanstack/react-query";

import { ErrorState, Loading } from "@/components/page";
import { useProject } from "@/components/project/context";
import { Badge } from "@/components/ui/badge";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import { apiGet } from "@/lib/api";
import type { Member } from "@/lib/types";

export default function ProjectOverview() {
  const { project } = useProject();
  const members = useQuery({
    queryKey: ["project", project.key, "members"],
    queryFn: () => apiGet<Member[]>(`/projects/${project.key}/members`),
  });
  return (
    <div className="grid gap-4 md:grid-cols-2">
      <Card>
        <CardHeader>
          <CardTitle>About</CardTitle>
        </CardHeader>
        <CardContent>
          <p className="whitespace-pre-wrap text-sm">{project.description || "No description yet."}</p>
        </CardContent>
      </Card>
      <Card>
        <CardHeader>
          <CardTitle>Members</CardTitle>
        </CardHeader>
        <CardContent>
          {members.isPending ? (
            <Loading />
          ) : members.error ? (
            <ErrorState error={members.error} />
          ) : (
            <ul className="flex flex-col gap-2">
              {members.data.map((m) => (
                <li key={m.user.id} className="flex items-center justify-between gap-2 text-sm">
                  <span>{m.user.display_name}</span>
                  <Badge>{m.role === "admin" ? "Project admin" : m.role === "member" ? "Member" : "View only"}</Badge>
                </li>
              ))}
            </ul>
          )}
        </CardContent>
      </Card>
    </div>
  );
}
