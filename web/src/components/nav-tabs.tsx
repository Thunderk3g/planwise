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
 * `level={2}` is for a second row under another row of tabs (a project's tabs, then the
 * settings' own): quieter pills instead of a second underlined row, so it is clear which row
 * is the page's and which belongs to the section.
 *
 * On a narrow screen the row scrolls sideways and the current tab is brought into view. Only
 * the row moves: the page itself is never scrolled.
 */
export function NavTabs({ label, tabs, level = 1, className }: { label: string; tabs: NavTab[]; level?: 1 | 2; className?: string }) {
  const pathname = usePathname();
  const row = useRef<HTMLElement>(null);
  const isCurrent = (tab: NavTab) => tab.current ?? (tab.exact ? pathname === tab.href : pathname === tab.href || pathname.startsWith(`${tab.href}/`));
  const currentHref = tabs.find(isCurrent)?.href;
  useEffect(() => {
    const nav = row.current;
    const link = nav?.querySelector<HTMLElement>("[aria-current='page']");
    if (!nav || !link || nav.scrollWidth <= nav.clientWidth) return;
    const box = nav.getBoundingClientRect();
    const tab = link.getBoundingClientRect();
    if (tab.left >= box.left && tab.right <= box.right) return;
    nav.scrollLeft += tab.left + tab.width / 2 - (box.left + box.width / 2);
  }, [currentHref]);
  return (
    <nav
      ref={row}
      aria-label={label}
      data-slot="nav-tabs"
      data-level={level}
      className={cn("-mx-1 flex overflow-x-auto px-1 [scrollbar-width:thin]", level === 1 ? "gap-0.5 border-b sm:gap-1" : "gap-1 py-0.5", className)}
    >
      {tabs.map((tab) => {
        const active = tab.href === currentHref;
        return (
          <Link
            key={tab.href}
            href={tab.href}
            aria-current={active ? "page" : undefined}
            className={cn(
              "text-sm whitespace-nowrap text-muted-foreground outline-none hover:text-foreground focus-visible:ring-[3px] focus-visible:ring-ring/50",
              level === 1
                ? "-mb-px rounded-t-md border-b-2 border-transparent px-2.5 py-2 hover:border-input focus-visible:ring-inset sm:px-3"
                : "rounded-md px-3 py-1.5 hover:bg-accent",
              active && (level === 1 ? "border-primary font-medium text-primary hover:border-primary hover:text-primary" : "bg-secondary font-medium text-secondary-foreground hover:bg-secondary"),
            )}
          >
            {tab.label}
          </Link>
        );
      })}
    </nav>
  );
}
