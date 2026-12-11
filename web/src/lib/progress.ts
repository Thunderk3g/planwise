import type { QueryClient } from "@tanstack/react-query";

/** The parts of a project that show how far along it is, or count its items. */
const PROGRESS_PARTS = ["outline", "stats", "sprints", "epics"] as const;

/**
 * After an item is created, moved to another status, moved to another list or epic, deleted
 * or restored, reload what shows how far along the project is: the project header, the Tasks
 * outline and its phase and list percentages, the dashboard, sprint and epic counts, the
 * projects list, the sidebar and home. Only what is on screen is fetched again now; the rest
 * reloads when it is next shown.
 *
 * It is deliberately NOT the whole ["project", key] prefix: statuses, labels, members and
 * custom fields do not change when an item does, and refetching them (with the whole
 * outline) after every saved field was the heaviest avoidable load in the app.
 */
export function refreshProgress(queryClient: QueryClient, projectKey: string) {
  void queryClient.invalidateQueries({ queryKey: ["project", projectKey], exact: true });
  for (const part of PROGRESS_PARTS) void queryClient.invalidateQueries({ queryKey: ["project", projectKey, part] });
  void queryClient.invalidateQueries({ queryKey: ["projects"] });
  void queryClient.invalidateQueries({ queryKey: ["home"] });
}

/**
 * After a change that does not move progress (a title, a due date, an assignee, labels):
 * the outline and the dashboard show those too, but nothing needs fetching now. Mark them
 * out of date, so they reload when their screen is next opened.
 */
export function markProjectStale(queryClient: QueryClient, projectKey: string) {
  for (const part of PROGRESS_PARTS) {
    void queryClient.invalidateQueries({ queryKey: ["project", projectKey, part], refetchType: "none" });
  }
  void queryClient.invalidateQueries({ queryKey: ["home"], refetchType: "none" });
}

type ProgressFields = {
  status: { id: string };
  task_list?: { id: string } | null;
  parent?: { id: string } | null;
  parent_task?: { id: string } | null;
  sprint_id?: string | null;
  deleted_at?: string | null;
};

/** Did a save change anything that the progress figures are worked out from? */
export function progressChanged(before: ProgressFields | undefined, after: ProgressFields): boolean {
  if (!before) return true;
  return (
    before.status.id !== after.status.id ||
    (before.task_list?.id ?? null) !== (after.task_list?.id ?? null) ||
    (before.parent?.id ?? null) !== (after.parent?.id ?? null) ||
    (before.parent_task?.id ?? null) !== (after.parent_task?.id ?? null) ||
    (before.sprint_id ?? null) !== (after.sprint_id ?? null) ||
    (before.deleted_at ?? null) !== (after.deleted_at ?? null)
  );
}
