import { cn } from "@/lib/utils";

const COLOURS = ["#0c66e4", "#1f845a", "#8270db", "#e2483d", "#b65c02", "#227d9b", "#ae4787", "#5b7f24"];

/** One steady colour for a name or key, so a project or person is the same colour everywhere. */
export function colourFor(text: string): string {
  let sum = 0;
  for (const char of text) sum = (sum * 31 + char.charCodeAt(0)) % 9973;
  return COLOURS[sum % COLOURS.length];
}

/** The small coloured square that stands for a project. */
export function ProjectAvatar({ projectKey, className }: { projectKey: string; className?: string }) {
  return (
    <span
      aria-hidden
      className={cn("inline-flex size-6 shrink-0 items-center justify-center rounded-[3px] text-xs font-bold text-white", className)}
      style={{ backgroundColor: colourFor(projectKey) }}
    >
      {projectKey.slice(0, 1)}
    </span>
  );
}
