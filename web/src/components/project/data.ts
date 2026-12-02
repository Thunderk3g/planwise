"use client";

import { useQuery } from "@tanstack/react-query";

import { apiGet } from "@/lib/api";
import type { Label, Member, Status, Template } from "@/lib/types";

export function useStatuses(key: string, enabled = true) {
  return useQuery({
    queryKey: ["project", key, "statuses"],
    queryFn: () => apiGet<Status[]>(`/projects/${key}/statuses`),
    enabled,
    staleTime: 60_000,
  });
}

export function useLabels(key: string, enabled = true) {
  return useQuery({
    queryKey: ["project", key, "labels"],
    queryFn: () => apiGet<Label[]>(`/projects/${key}/labels`),
    enabled,
    staleTime: 60_000,
  });
}

export function useMembers(key: string, enabled = true) {
  return useQuery({
    queryKey: ["project", key, "members"],
    queryFn: () => apiGet<Member[]>(`/projects/${key}/members`),
    enabled,
    staleTime: 60_000,
  });
}

export function useTemplates(key: string, enabled = true) {
  return useQuery({
    queryKey: ["templates", key],
    queryFn: () => apiGet<Template[]>(`/templates?project=${encodeURIComponent(key)}`),
    enabled,
    staleTime: 10 * 60_000,
  });
}

/** Active members, for assignee pickers and @mentions. */
export function activePeople(members: Member[] | undefined) {
  return (members ?? []).filter((m) => m.user.is_active).map((m) => ({ id: m.user.id, display_name: m.user.display_name }));
}
