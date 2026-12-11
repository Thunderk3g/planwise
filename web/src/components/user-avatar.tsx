import { colourFor } from "@/components/project/avatar";
import { Avatar, AvatarFallback } from "@/components/ui/avatar";
import { cn } from "@/lib/utils";

export function initials(name: string) {
  return name
    .split(/\s+/)
    .map((part) => part[0])
    .join("")
    .slice(0, 2)
    .toUpperCase();
}

/**
 * A person as a coloured circle with their initials; the same person is the same colour
 * everywhere. It is decoration: put the name beside it, or pass `label` when the circle
 * stands alone (then it is announced and shown as a tooltip).
 */
export function UserAvatar({
  name,
  size = "sm",
  label = false,
  className,
}: {
  name: string;
  size?: "sm" | "default" | "lg";
  /** Announce the name: for an avatar with no name next to it. */
  label?: boolean;
  className?: string;
}) {
  return (
    <Avatar
      size={size}
      className={className}
      {...(label ? { role: "img", "aria-label": name, title: name } : { "aria-hidden": true })}
    >
      <AvatarFallback
        className={cn("font-semibold text-white", size === "sm" ? "text-[10px]" : "text-xs")}
        style={{ backgroundColor: colourFor(name) }}
      >
        {initials(name)}
      </AvatarFallback>
    </Avatar>
  );
}
