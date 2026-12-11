import type { Category, IssueType } from "@/lib/types";

export const PRIORITIES: { value: number; label: string; symbol: string }[] = [
  { value: 1, label: "Highest", symbol: "⇈" },
  { value: 2, label: "High", symbol: "↑" },
  { value: 3, label: "Medium", symbol: "＝" },
  { value: 4, label: "Low", symbol: "↓" },
  { value: 5, label: "Lowest", symbol: "⇊" },
];

export const PRIORITY_LABEL: Record<number, string> = Object.fromEntries(
  PRIORITIES.map((p) => [p.value, p.label]),
);

export const TYPES: { value: IssueType; label: string; symbol: string }[] = [
  { value: "task", label: "Task", symbol: "📝" },
  { value: "bug", label: "Bug", symbol: "🐞" },
  { value: "story", label: "Story", symbol: "📖" },
  { value: "epic", label: "Epic", symbol: "⚡" },
];

export const TYPE_LABEL: Record<IssueType, string> = Object.fromEntries(
  TYPES.map((t) => [t.value, t.label]),
) as Record<IssueType, string>;

export const CATEGORY_LABEL: Record<Category, string> = {
  todo: "To Do",
  in_progress: "In Progress",
  done: "Done",
};

export const LABEL_COLORS: Record<string, string> = {
  gray: "bg-slate-200 text-slate-900 dark:bg-slate-700 dark:text-slate-50",
  red: "bg-red-200 text-red-950 dark:bg-red-900 dark:text-red-50",
  orange: "bg-orange-200 text-orange-950 dark:bg-orange-900 dark:text-orange-50",
  yellow: "bg-yellow-200 text-yellow-950 dark:bg-yellow-800 dark:text-yellow-50",
  green: "bg-green-200 text-green-950 dark:bg-green-900 dark:text-green-50",
  teal: "bg-teal-200 text-teal-950 dark:bg-teal-900 dark:text-teal-50",
  blue: "bg-blue-200 text-blue-950 dark:bg-blue-900 dark:text-blue-50",
  purple: "bg-purple-200 text-purple-950 dark:bg-purple-900 dark:text-purple-50",
  pink: "bg-pink-200 text-pink-950 dark:bg-pink-900 dark:text-pink-50",
};

/** "MKT-42" -> "MKT" */
export function projectKeyOf(issueKey: string): string {
  return issueKey.split("-")[0].toUpperCase();
}

export function isOverdue(due: string | null, category: Category): boolean {
  if (!due || category === "done") return false;
  const today = new Date();
  const iso = new Date(today.getTime() - today.getTimezoneOffset() * 60_000).toISOString().slice(0, 10);
  return due < iso;
}
