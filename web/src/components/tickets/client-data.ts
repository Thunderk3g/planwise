"use client";

import { useQuery } from "@tanstack/react-query";

import { apiGet } from "@/lib/api";
import type { ClientRef } from "@/lib/types";

/** Active clients, by name, for pickers (any staff member can read them). */
export function useClients(enabled = true) {
  return useQuery({
    queryKey: ["clients"],
    queryFn: () => apiGet<ClientRef[]>("/clients"),
    enabled,
    staleTime: 60_000,
  });
}

/** Active clients plus the current one when it is no longer active, so a picker can still show it. */
export function clientOptions(clients: ClientRef[] | undefined, current: ClientRef | null | undefined): ClientRef[] {
  const options = [...(clients ?? [])];
  if (current && !options.some((c) => c.id === current.id)) {
    options.push({ id: current.id, name: `${current.name} (inactive)` });
  }
  return options;
}
