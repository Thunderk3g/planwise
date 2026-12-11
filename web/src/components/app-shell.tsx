"use client";

import { useQuery } from "@tanstack/react-query";
import Link from "next/link";
import { usePathname, useRouter } from "next/navigation";
import { useEffect, useRef, useState, type ReactNode } from "react";

import { Bell } from "@/components/bell";
import { useMe, useSignOut } from "@/components/session";
import { Button } from "@/components/ui/button";
import { apiGet } from "@/lib/api";
import type { StatusCheck } from "@/lib/types";
import { cn } from "@/lib/utils";

/** `staffOnly` items are never shown to portal-only (requester) accounts. */
export type NavItem = { href: string; label: string; adminOnly?: boolean; staffOnly?: boolean };

export const NAV: NavItem[] = [
  { href: "/", label: "Home" },
  { href: "/my-work", label: "My work" },
  { href: "/projects", label: "Projects" },
  { href: "/timesheet", label: "Timesheet" },
  { href: "/calendar", label: "Calendar" },
  { href: "/support", label: "Support", staffOnly: true },
  { href: "/search", label: "Search" },
  { href: "/portal", label: "Help portal" },
  { href: "/admin", label: "Admin", adminOnly: true },
];

function isActive(pathname: string, href: string) {
  if (href === "/") return pathname === "/";
  return pathname === href || pathname.startsWith(`${href}/`);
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
    <div className="flex min-h-dvh flex-col">
      <a
        href="#main"
        className="sr-only focus:not-sr-only focus:absolute focus:left-2 focus:top-2 focus:z-50 focus:rounded focus:bg-background focus:px-3 focus:py-2"
      >
        Skip to content
      </a>
      <header className="sticky top-0 z-30 border-b bg-background/95 backdrop-blur">
        <div className="mx-auto flex h-14 max-w-7xl items-center gap-3 px-3 sm:px-4">
          <Button
            variant="ghost"
            size="icon"
            className="md:hidden"
            aria-label="Menu"
            aria-expanded={menuOpen}
            onClick={() => setMenuOpen((open) => !open)}
          >
            <span aria-hidden className="text-xl leading-none">
              ☰
            </span>
          </Button>
          <Link href="/" className="font-bold tracking-tight">
            TaskHub
          </Link>
          <nav aria-label="Main" className="hidden items-center gap-1 md:flex">
            {items.map((item) => (
              <Link
                key={item.href}
                href={item.href}
                aria-current={isActive(pathname, item.href) ? "page" : undefined}
                className={cn(
                  "rounded-md px-3 py-2 text-sm text-muted-foreground hover:bg-accent hover:text-foreground",
                  isActive(pathname, item.href) && "bg-accent font-medium text-foreground",
                )}
              >
                {item.label}
              </Link>
            ))}
          </nav>
          <div className="ml-auto flex items-center gap-2">
            <HeaderSearch />
            {actions}
            <Bell />
            <UserMenu />
          </div>
        </div>
        {menuOpen ? (
          <nav aria-label="Main" className="flex flex-col border-t px-3 py-2 md:hidden">
            {items.map((item) => (
              <Link
                key={item.href}
                href={item.href}
                aria-current={isActive(pathname, item.href) ? "page" : undefined}
                className="rounded-md px-3 py-3 text-base hover:bg-accent"
              >
                {item.label}
              </Link>
            ))}
          </nav>
        ) : null}
      </header>
      {me.user.is_admin ? <AdminBanner /> : null}
      <main id="main" className="mx-auto w-full max-w-7xl flex-1 px-3 py-6 sm:px-4">
        {children}
      </main>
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
        className="rounded-full bg-muted font-semibold"
      >
        {initials}
      </Button>
      {open ? (
        <div className="absolute right-0 mt-2 w-56 rounded-md border bg-card p-1 shadow-lg" role="menu">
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

/** Shown to global Admins while any status check needs attention (architecture.md 9.6). */
function AdminBanner() {
  const { data } = useQuery({
    queryKey: ["admin", "status"],
    queryFn: () => apiGet<{ level: string; checks: StatusCheck[] }>("/admin/status"),
    refetchInterval: 5 * 60_000,
    staleTime: 60_000,
  });
  if (!data || data.level === "ok") return null;
  const problems = data.checks.filter((check) => check.level !== "ok");
  return (
    <div
      role="status"
      className={cn(
        "border-b px-4 py-2 text-center text-sm",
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
      className="hidden lg:block"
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
        placeholder="Search or MKT-42"
        className="h-9 w-56 rounded-md border border-input bg-background px-3 text-sm focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring"
      />
    </form>
  );
}
