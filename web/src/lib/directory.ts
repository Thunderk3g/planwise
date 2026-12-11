/**
 * Everyone with an active account, for the pickers that list people (project owner, team
 * members, the Person filter of the time report).
 *
 * GET /users answers one page at a time (50 by default, 200 at most) and says in
 * X-Total-Count how many people there are. A picker that read only the first page could
 * not choose anyone after it and nothing said so. This reads page after page until it has
 * everyone; `total` says how many there are, should the ceiling below ever be reached.
 */
import { useQuery } from "@tanstack/react-query";

import { request, toApiError } from "@/lib/api";
import type { DirectoryUser } from "@/lib/types";

const PAGE = 200;
/** A ceiling so a mistake on the server cannot make a tab ask for ever: 2,000 people. */
const MAX_PAGES = 10;

export type Directory = { people: DirectoryUser[]; total: number };

export async function fetchDirectory(): Promise<Directory> {
  const people: DirectoryUser[] = [];
  const seen = new Set<string>();
  let total = 0;
  for (let page = 0; page < MAX_PAGES; page += 1) {
    const response = await request<Response>("GET", `/users?limit=${PAGE}&offset=${page * PAGE}`, { rawResponse: true });
    if (!response.ok) throw await toApiError(response);
    const batch = (await response.json()) as DirectoryUser[];
    for (const person of batch) {
      // Someone added between two pages can shift a person onto the next page: keep one.
      if (seen.has(person.id)) continue;
      seen.add(person.id);
      people.push(person);
    }
    // A server without paging sends no total: what it sent is all there is to read.
    const header = response.headers.get("x-total-count");
    total = header === null ? people.length : Math.max(Number(header) || 0, people.length);
    if (header === null || batch.length < PAGE || people.length >= total) break;
  }
  return { people, total };
}

export function useDirectory() {
  return useQuery({ queryKey: ["users", "everyone"], queryFn: fetchDirectory, staleTime: 60_000 });
}

/** Said under a picker in the rare case that the list is still not complete. */
export function directoryCut(directory: Directory | undefined): string | null {
  if (!directory || directory.total <= directory.people.length) return null;
  const missing = directory.total - directory.people.length;
  return `${missing} more ${missing === 1 ? "person is" : "people are"} not listed here. Ask a Planwise admin if you can't find someone.`;
}
