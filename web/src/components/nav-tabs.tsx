"use client";

import Link from "next/link";
import { usePathname } from "next/navigation";
import { useEffect, useRef } from "react";

import { cn } from "@/lib/utils";

export type NavTab = {
  href: string;
  label: string;
  /** Current only on exactly this path, not on paths under it (a section's first tab). */
  exact?: boolean;
  /**
   * Say yourself whether this is the current tab, for tabs told apart by something other
   * than the path (project settings: ?tab=members). Leave it out to go by the path.
   */
  current?: boolean;
};

/**
 * Tabs that are pages: each one is a real link, so it can be opened in a new tab, bookmarked
 * and shared, and the browser's Back button works. The current one has aria-current="page".
 * For tabs that only swap content on one page, use Tabs from "@/components/ui/tabs".
 *
 * On a narrow screen the row scrolls sideways and the current tab is brought into view.
 */
export function NavTabs({ label, tabs, className }: { label: string; tabs: NavTab[]; className?: string }) {
  const pathname = usePathname();
  const current = useRef<HTMLAnchorElement>(null);
  useEffect(() => {
    current.current?.scrollIntoView({ block: "nearest", inline: "center" });
  }, [pathname]);
  return (
    <nav aria-label={label} data-slot="nav-tabs" className={cn("-mx-1 flex gap-0.5 overflow-x-auto border-b px-1 [scrollbar-width:thin] sm:gap-1", className)}>
      {tabs.map((tab) => {
        const active = tab.current ?? (tab.exact ? pathname === tab.href : pathname === tab.href || pathname.startsWith(`${tab.href}/`));
        return (
          <Link
            key={tab.href}
            href={tab.href}
            ref={active ? current : undefined}
            aria-current={active ? "page" : undefined}
            className={cn(
              "-mb-px rounded-t-md border-b-2 border-transparent px-2.5 py-2 text-sm whitespace-nowrap text-muted-foreground outline-none hover:border-input hover:text-foreground focus-visible:ring-[3px] focus-visible:ring-ring/50 focus-visible:ring-inset sm:px-3",
              active && "border-primary font-medium text-primary hover:border-primary hover:text-primary",
            )}
          >
            {tab.label}
          </Link>
        );
      })}
    </nav>
  );
}
