/**
 * Some lists are cut on the server at a fixed number and the answer does not say so. Until
 * the API reports it, a list that is exactly as long as its cap is taken to be cut, and the
 * screen says so instead of looking complete.
 */
export const CAPS = {
  /** Items with a due date in a calendar month (api: services/search.py). */
  calendar: 500,
  /** Time entries on the Approvals page (api: services/timelogs.py). */
  approvals: 200,
  /** Files on a project's Documents page (api: services/planning.py). */
  documents: 500,
  /** Meetings in a project's list (api: services/meetings.py). */
  meetings: 200,
  /** The most items one request for a list of items returns. */
  issues: 200,
} as const;

/** A sentence for the screen when `count` has reached `cap`, else null. */
export function cutNote(count: number, cap: number, what: string, rest = ""): string | null {
  return count >= cap ? `Only the first ${cap} ${what} are shown.${rest ? ` ${rest}` : ""}` : null;
}

/** A counter read from a list's length: "200+" once the list has reached its cap. */
export function cappedCount(count: number | undefined, cap: number): string | undefined {
  if (count === undefined) return undefined;
  return count >= cap ? `${cap}+` : String(count);
}
