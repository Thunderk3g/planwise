import type { QueryClient } from "@tanstack/react-query";

/**
 * After an item is created, moved to another status, deleted or restored, reload everything
 * that shows how far along the project is: the project header, the Tasks outline and its
 * phase and list percentages, the dashboard, the projects list, the sidebar and home. Only
 * what is on screen is fetched again now; the rest reloads when it is next shown.
 */
export function refreshProgress(queryClient: QueryClient, projectKey: string) {
  void queryClient.invalidateQueries({ queryKey: ["project", projectKey] });
  void queryClient.invalidateQueries({ queryKey: ["projects"] });
  void queryClient.invalidateQueries({ queryKey: ["home"] });
}
