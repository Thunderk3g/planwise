/**
 * The shape of a side menu, as data. A shell (components/app-shell.tsx for the people who do
 * the work; a requester portal later) passes its own groups to <ShellNav>; nothing here
 * knows which places exist.
 */
import type { LucideIcon } from "lucide-react";

export type NavItem = {
  href: string;
  label: string;
  icon: LucideIcon;
  /** Only for Planwise admins. */
  adminOnly?: boolean;
  /** Only for staff (the people who work in projects), not for requesters. */
  staffOnly?: boolean;
  /** Current only on exactly this path. "/" is always exact. */
  exact?: boolean;
};

export type NavGroup = {
  id: string;
  /** The small heading above the group. Leave it out for the first, most-used group. */
  label?: string;
  items: NavItem[];
};

export type NavAudience = { isAdmin: boolean; isStaff: boolean };

/** The groups this person may see; a group with nothing left in it is dropped. */
export function visibleNav(groups: NavGroup[], audience: NavAudience): NavGroup[] {
  return groups
    .map((group) => ({
      ...group,
      items: group.items.filter((item) => (!item.adminOnly || audience.isAdmin) && (!item.staffOnly || audience.isStaff)),
    }))
    .filter((group) => group.items.length > 0);
}

export function isActivePath(pathname: string, href: string, exact = false): boolean {
  if (href === "/" || exact) return pathname === href;
  return pathname === href || pathname.startsWith(`${href}/`);
}
