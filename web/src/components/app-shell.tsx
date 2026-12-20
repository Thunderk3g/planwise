"use client";

import { useQuery } from "@tanstack/react-query";
import Link from "next/link";
import { usePathname, useRouter } from "next/navigation";
import { useEffect, useRef, useState, type ReactNode } from "react";

import { Bell } from "@/components/bell";
import { ReminderAlerts } from "@/components/reminder-alerts";
import { BuiltBy } from "@/components/brand";
import { ProjectAvatar } from "@/components/project/avatar";
import { useMe, useSignOut } from "@/components/session";
import { Button } from "@/components/ui/button";
import { apiGet } from "@/lib/api";
import type { Project, StatusCheck } from "@/lib/types";
import { cn } from "@/lib/utils";

/** `staffOnly` items are never shown to portal-only (requester) accounts. */
export type NavItem = { href: string; label: string; adminOnly?: boolean; staffOnly?: boolean };

export const NAV: NavItem[] = [
  { href: "/", label: "Home" },
  { href: "/my-work", label: "My work" },
  { href: "/projects", label: "Projects" },
  { href: "/timesheet", label: "Timesheet" },
  { href: "/calendar", label: "Calendar" },
  { href: "/reports", label: "Reports" },
  { href: "/support", label: "Support", staffOnly: true },
  { href: "/search", label: "Search" },
  { href: "/portal", label: "Help portal" },
  { href: "/admin", label: "Admin", adminOnly: true },
];

/** One plain line icon per place. Decorative: the label beside it carries the name. */
const ICONS: Record<string, ReactNode> = {
  "/": <path d="M3 9.5 10 4l7 5.5V16a1 1 0 0 1-1 1h-3.5v-4.5h-5V17H4a1 1 0 0 1-1-1z" />,
  "/my-work": (
    <>
      <circle cx="10" cy="10" r="7" />
      <path d="m7 10.2 2.1 2.1L13.2 8" />
    </>
  ),
  "/projects": <path d="M3 6a1 1 0 0 1 1-1h3.6l1.6 1.8H16a1 1 0 0 1 1 1V15a1 1 0 0 1-1 1H4a1 1 0 0 1-1-1z" />,
  "/timesheet": (
    <>
      <circle cx="10" cy="10" r="7" />
      <path d="M10 6.2V10l2.6 1.6" />
    </>
  ),
  "/calendar": (
    <>
      <rect x="3" y="4.5" width="14" height="12.5" rx="1.5" />
      <path d="M3 8.5h14M7 3v3M13 3v3" />
    </>
  ),
  "/reports": <path d="M4 16.5V10M8.5 16.5V4M13 16.5V8M17 16.5H3" />,
  "/search": (
    <>
      <circle cx="9" cy="9" r="5.5" />
      <path d="m13.2 13.2 3.8 3.8" />
    </>
  ),
  "/admin": (
    <>
      <path d="M4 6h7M15 6h1M4 14h1M9 14h7" />
      <circle cx="13" cy="6" r="2" />
      <circle cx="7" cy="14" r="2" />
    </>
  ),
  // The help desk: a headset for the support team's reports, a speech bubble for the portal
  // where requests are raised, and a list for "My tickets" inside the portal.
  "/support": (
    <>
      <path d="M4.5 11V9.5a5.5 5.5 0 0 1 11 0V11" />
      <rect x="3" y="10.5" width="3" height="4.5" rx="1" />
      <rect x="14" y="10.5" width="3" height="4.5" rx="1" />
      <path d="M15.5 15v.3a2 2 0 0 1-2 2H11" />
    </>
  ),
  "/portal": (
    <>
      <path d="M4 4h12a1 1 0 0 1 1 1v7.5a1 1 0 0 1-1 1H9.5L6 16.5v-3H4a1 1 0 0 1-1-1V5a1 1 0 0 1 1-1z" />
      <path d="M7 7.7h6M7 10.2h3.5" />
    </>
  ),
  "/portal/tickets": (
    <>
      <rect x="3.5" y="3.5" width="13" height="13" rx="1.5" />
      <path d="M6.5 7.5h7M6.5 10h7M6.5 12.5h4" />
    </>
  ),
};

function NavIcon({ href }: { href: string }) {
  return (
    <svg viewBox="0 0 20 20" className="size-[18px] shrink-0" fill="none" stroke="currentColor" strokeWidth="1.5" strokeLinecap="round" strokeLinejoin="round" aria-hidden>
      {ICONS[href]}
    </svg>
  );
}

function isActive(pathname: string, href: string) {
  if (href === "/") return pathname === "/";
  return pathname === href || pathname.startsWith(`${href}/`);
}

/** The menu's links. `current` overrides which link counts as the current place (the help portal). */
export function NavLinks({
  items,
  pathname,
  roomy = false,
  current = isActive,
}: {
  items: NavItem[];
  pathname: string;
  roomy?: boolean;
  current?: (pathname: string, href: string) => boolean;
}) {
  return (
    <>
      {items.map((item) => {
        const active = current(pathname, item.href);
        return (
          <Link
            key={item.href}
            href={item.href}
            aria-current={active ? "page" : undefined}
            className={cn(
              "flex items-center gap-2.5 rounded-md px-2.5 text-sm text-muted-foreground hover:bg-border/60 hover:text-foreground",
              roomy ? "py-3 text-base" : "py-1.5",
              active && "bg-selected font-medium text-selected-foreground shadow-[inset_3px_0_0_var(--primary)] hover:bg-selected hover:text-selected-foreground",
            )}
          >
            <NavIcon href={item.href} />
            {item.label}
          </Link>
        );
      })}
    </>
  );
}

/** The projects the person can see, for one-click switching from any screen. */
function SideProjects({ pathname }: { pathname: string }) {
  const projects = useQuery({
    queryKey: ["projects", { archived: false }],
    queryFn: () => apiGet<Project[]>("/projects"),
    staleTime: 60_000,
  });
  const list = projects.data ?? [];
  if (!list.length) return null;
  const shown = list.slice(0, 8);
  return (
    <nav aria-label="Your projects" className="mt-6 flex flex-col gap-0.5">
      <h2 className="px-2.5 pb-1 text-xs font-semibold text-muted-foreground">Your projects</h2>
      {shown.map((project) => {
        const active = pathname === `/p/${project.key}` || pathname.startsWith(`/p/${project.key}/`);
        return (
          <Link
            key={project.id}
            href={`/p/${project.key}`}
            aria-current={active ? "true" : undefined}
            title={project.name}
            className={cn(
              "flex items-center gap-2.5 rounded-md px-2.5 py-1.5 text-sm text-muted-foreground hover:bg-border/60 hover:text-foreground",
              active && "bg-selected font-medium text-selected-foreground shadow-[inset_3px_0_0_var(--primary)] hover:bg-selected hover:text-selected-foreground",
            )}
          >
            <ProjectAvatar projectKey={project.key} className="size-5 text-[10px]" />
            <span className="truncate">{project.name}</span>
          </Link>
        );
      })}
      {list.length > shown.length ? (
        <Link href="/projects" className="px-2.5 py-1.5 text-sm text-muted-foreground underline hover:text-foreground">
          All {list.length} projects
        </Link>
      ) : null}
    </nav>
  );
}

export function AppShell({
  children,
  actions,
  nav = NAV,
}: {
  children: ReactNode;
  actions?: ReactNode;
  nav?: NavItem[];
}) {
  const me = useMe();
  const pathname = usePathname();
  const [menuOpen, setMenuOpen] = useState(false);
  const requester = me.user.account_type === "requester";
  const items = nav.filter((item) => (!item.adminOnly || me.user.is_admin) && (!item.staffOnly || !requester));

  // Close the phone menu after navigating.
  const lastPath = useRef(pathname);
  useEffect(() => {
    if (lastPath.current !== pathname) {
      lastPath.current = pathname;
      setMenuOpen(false);
    }
  }, [pathname]);

  return (
    <div className="flex min-h-dvh">
      <a
        href="#main"
        className="sr-only focus:not-sr-only focus:absolute focus:left-2 focus:top-2 focus:z-50 focus:rounded focus:bg-card focus:px-3 focus:py-2"
      >
        Skip to content
      </a>
      {/* One navigation frame on every screen: places on the left, the work on the right. */}
      <aside className="sticky top-0 hidden h-dvh w-52 shrink-0 flex-col overflow-y-auto border-r bg-sidebar px-2.5 pb-4 lg:flex 2xl:w-56 print:hidden">
        <Link href="/" className="flex h-14 shrink-0 items-center px-2.5 text-lg font-bold tracking-tight">
          Planwise
        </Link>
        <nav aria-label="Main" className="flex flex-col gap-0.5">
          <NavLinks items={items} pathname={pathname} />
        </nav>
        <SideProjects pathname={pathname} />
        <BuiltBy className="mt-auto shrink-0 px-2.5 pt-4" />
      </aside>
      <div className="flex min-w-0 flex-1 flex-col">
        <header className="sticky top-0 z-30 border-b bg-card/95 backdrop-blur print:hidden">
          <div className="flex h-14 items-center gap-2 px-3 sm:gap-3 sm:px-4 lg:px-6">
            <Button
              variant="ghost"
              size="icon"
              className="lg:hidden"
              aria-label="Menu"
              aria-expanded={menuOpen}
              onClick={() => setMenuOpen((open) => !open)}
            >
              <span aria-hidden className="text-xl leading-none">
                ☰
              </span>
            </Button>
            <Link href="/" className="font-bold tracking-tight lg:hidden">
              Planwise
            </Link>
            <HeaderSearch />
            <div className="ml-auto flex items-center gap-2">
              {actions}
              <Bell />
              <ReminderAlerts />
              <UserMenu />
            </div>
          </div>
          {menuOpen ? (
            <nav aria-label="Main" className="grid max-h-[calc(100dvh-3.5rem)] gap-x-2 overflow-y-auto border-t px-3 py-2 sm:grid-cols-2 lg:hidden">
              <NavLinks items={items} pathname={pathname} roomy />
              <div className="sm:col-span-2"><BuiltBy className="px-2.5 pb-1 pt-3" /></div>
            </nav>
          ) : null}
        </header>
        <LicenceBanner />
        {me.user.is_admin ? <AdminBanner /> : null}
        <main id="main" className="mx-auto w-full max-w-[120rem] flex-1 px-3 py-4 sm:px-4 sm:py-5 lg:px-6 print:max-w-none print:p-0">
          {children}
          <p className="mt-8 hidden text-center text-xs text-muted-foreground print:block">Planwise · Built by Wisp-tech</p>
        </main>
      </div>
    </div>
  );
}

/** The account menu. `links` replaces "Your settings" (the help portal shows its own links). */
export function UserMenu({ links = [{ href: "/settings", label: "Your settings" }] }: { links?: { href: string; label: string }[] }) {
  const me = useMe();
  const signOut = useSignOut();
  const [open, setOpen] = useState(false);
  const ref = useRef<HTMLDivElement>(null);

  useEffect(() => {
    if (!open) return;
    const close = (event: MouseEvent) => {
      if (ref.current && !ref.current.contains(event.target as Node)) setOpen(false);
    };
    const onKey = (event: KeyboardEvent) => event.key === "Escape" && setOpen(false);
    document.addEventListener("mousedown", close);
    document.addEventListener("keydown", onKey);
    return () => {
      document.removeEventListener("mousedown", close);
      document.removeEventListener("keydown", onKey);
    };
  }, [open]);

  const initials = me.user.display_name
    .split(/\s+/)
    .map((part) => part[0])
    .join("")
    .slice(0, 2)
    .toUpperCase();

  return (
    <div className="relative" ref={ref}>
      <Button
        variant="ghost"
        size="icon"
        aria-label={`Account: ${me.user.display_name}`}
        aria-expanded={open}
        onClick={() => setOpen((value) => !value)}
        className="rounded-full bg-primary text-xs font-semibold text-primary-foreground hover:bg-primary/90"
      >
        {initials}
      </Button>
      {open ? (
        <div className="absolute right-0 mt-2 w-56 rounded-lg border bg-card p-1 shadow-lg" role="menu">
          <div className="px-3 py-2 text-sm">
            <div className="font-medium">{me.user.display_name}</div>
            <div className="truncate text-muted-foreground">{me.user.email}</div>
          </div>
          {links.map((link) => (
            <Link
              key={link.href}
              href={link.href}
              role="menuitem"
              className="block rounded px-3 py-2 text-sm hover:bg-accent"
              onClick={() => setOpen(false)}
            >
              {link.label}
            </Link>
          ))}
          <button
            type="button"
            role="menuitem"
            className="block w-full rounded px-3 py-2 text-left text-sm hover:bg-accent"
            onClick={() => void signOut()}
          >
            Sign out
          </button>
        </div>
      ) : null}
    </div>
  );
}

const LICENCE_DAY = new Intl.DateTimeFormat("en-GB", { day: "numeric", month: "short", year: "numeric", timeZone: "UTC" });

/**
 * The licence fixed in the code (api/app/licence.py). Once it has ended everyone sees that
 * Planwise is read-only; in its last 30 days admins see how many days are left.
 */
function LicenceBanner() {
  const me = useMe();
  const licence = me.licence;
  const end = LICENCE_DAY.format(new Date(`${licence.end}T00:00:00Z`));
  if (licence.expired) {
    return (
      <div role="status" className="border-b bg-danger/10 px-4 py-2 text-center text-sm print:hidden">
        <strong>The Planwise licence ended on {end}.</strong> Planwise is read-only: you can view and export your work, but not
        change anything. {me.user.is_admin ? "Ask Wisp-tech to renew the licence." : "Ask your Planwise admin about renewing it."}
      </div>
    );
  }
  if (licence.ending_soon && me.user.is_admin) {
    return (
      <div role="status" className="border-b bg-amber-100 px-4 py-2 text-center text-sm dark:bg-amber-950 print:hidden">
        The Planwise licence ends on <strong>{end}</strong>, in {licence.days_left} {licence.days_left === 1 ? "day" : "days"}. After
        that Planwise becomes read-only. Ask Wisp-tech to renew it.
      </div>
    );
  }
  return null;
}

/** Shown to global Admins while any status check needs attention (architecture.md 9.6). */
function AdminBanner() {
  const { data } = useQuery({
    queryKey: ["admin", "status"],
    queryFn: () => apiGet<{ level: string; checks: StatusCheck[] }>("/admin/status"),
    refetchInterval: 5 * 60_000,
    staleTime: 60_000,
  });
  // The licence has its own banner (LicenceBanner).
  const problems = (data?.checks ?? []).filter((check) => check.level !== "ok" && check.key !== "licence");
  if (!data || !problems.length) return null;
  return (
    <div
      role="status"
      className={cn(
        "border-b px-4 py-2 text-center text-sm print:hidden",
        data.level === "critical" ? "bg-danger/15" : "bg-amber-100 dark:bg-amber-950",
      )}
    >
      Needs attention: {problems.map((p) => p.title).join(", ")}.{" "}
      <Link href="/admin/status" className="font-medium underline">
        Open the status page
      </Link>
    </div>
  );
}

/** Enter searches; an item key (MKT-42, mkt-४२) opens the item directly (architecture.md 7). */
function HeaderSearch() {
  const router = useRouter();
  const [text, setText] = useState("");
  return (
    <form
      role="search"
      className="hidden min-w-0 flex-1 sm:block"
      onSubmit={(event) => {
        event.preventDefault();
        const query = text.trim();
        if (!query) return;
        const digits = query.replace(/[०-९]/g, (d) => String("०१२३४५६७८९".indexOf(d)));
        const key = /^([A-Za-z][A-Za-z0-9]{1,9})-(\d{1,9})$/.exec(digits);
        setText("");
        router.push(key ? `/i/${key[1].toUpperCase()}-${key[2]}` : `/search?q=${encodeURIComponent(query)}`);
      }}
    >
      <label htmlFor="header-search" className="sr-only">
        Quick search (words or an item key)
      </label>
      <input
        id="header-search"
        type="search"
        value={text}
        onChange={(e) => setText(e.target.value)}
        placeholder="Search, or type an item key"
        className="h-9 w-full max-w-sm rounded-md border border-input bg-background px-3 text-sm placeholder:text-muted-foreground focus-visible:border-ring focus-visible:bg-card focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring/30"
      />
    </form>
  );
}
