"use client";

import { useQuery } from "@tanstack/react-query";

import { apiGet } from "@/lib/api";
import type { ServiceDesk } from "@/lib/types";

export function serviceDeskKey(projectKey: string) {
  return ["project", projectKey, "service-desk"] as const;
}

export function useServiceDesk(projectKey: string, enabled = true) {
  return useQuery({
    queryKey: serviceDeskKey(projectKey),
    queryFn: () => apiGet<ServiceDesk>(`/projects/${encodeURIComponent(projectKey)}/service-desk`),
    enabled,
    staleTime: 60_000,
  });
}
