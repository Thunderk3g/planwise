"use client";

import Link from "next/link";
import { usePathname } from "next/navigation";
import { useEffect, useRef, useState, type ReactNode } from "react";

import { NavLinks, UserMenu, type NavItem } from "@/components/app-shell";
import { Bell } from "@/components/bell";
import { BuiltBy } from "@/components/brand";
import { useMe } from "@/components/session";
import { Button, buttonVariants } from "@/components/ui/button";
import { cn } from "@/lib/utils";

const NAV: NavItem[] = [
  { href: "/portal", label: "Get help" },
  { href: "/portal/tickets", label: "My tickets" },
];
/** Staff also get the way back to the app they came from. */
const STAFF_NAV: NavItem[] = [{ href: "/", label: "Back to Planwise" }];

function isCurrent(pathname: string, href: string) {
  if (href === "/portal") return pathname === "/portal" || pathname.startsWith("/portal/new");
  if (href === "/portal/tickets") return pathname.startsWith("/portal/tickets") || pathname.startsWith("/portal/t/");
  return false;
}

/**
 * The help portal's frame, for everyone who raises a request. It is the app's frame made
 * simpler: the same side menu and header, with two places, no search and no projects.
 */
export function PortalShell({ children }: { children: ReactNode }) {
  const me = useMe();
  const pathname = usePathname();
  const [menuOpen, setMenuOpen] = useState(false);
  const staff = me.user.account_type !== "requester";
  const links = staff
    ? [{ href: "/settings", label: "Your settings" }]
    : [
        { href: "/portal/notifications", label: "Notifications" },
        { href: "/portal/settings", label: "Your settings" },
      ];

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
      <aside className="sticky top-0 hidden h-dvh w-52 shrink-0 flex-col overflow-y-auto border-r bg-sidebar px-2.5 pb-4 lg:flex 2xl:w-56 print:hidden">
        <Link href="/portal" className="flex h-14 shrink-0 items-center px-2.5 text-lg font-bold tracking-tight">
          Planwise
        </Link>
        <nav aria-label="Help portal" className="flex flex-col gap-0.5">
          <h2 className="px-2.5 pb-1 text-xs font-semibold text-muted-foreground">Help portal</h2>
          <NavLinks items={NAV} pathname={pathname} current={isCurrent} />
        </nav>
        {staff ? (
          <nav aria-label="Planwise" className="mt-6 flex flex-col gap-0.5">
            <h2 className="px-2.5 pb-1 text-xs font-semibold text-muted-foreground">Your work</h2>
            <NavLinks items={STAFF_NAV} pathname={pathname} current={isCurrent} />
          </nav>
        ) : null}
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
            <Link href="/portal" className="font-bold tracking-tight lg:hidden">
              Planwise
            </Link>
            <span className="hidden text-sm text-muted-foreground min-[420px]:inline lg:text-base lg:font-semibold lg:text-foreground">
              Help portal
            </span>
            <div className="ml-auto flex items-center gap-2">
              {pathname === "/portal" || pathname.startsWith("/portal/new") ? null : (
                <Link href="/portal" className={cn(buttonVariants(), "px-3")}>
                  <span aria-hidden>+</span> New request
                </Link>
              )}
              <Bell allHref="/portal/notifications" />
              <UserMenu links={links} />
            </div>
          </div>
          {menuOpen ? (
            <nav aria-label="Help portal" className="grid max-h-[calc(100dvh-3.5rem)] gap-x-2 overflow-y-auto border-t px-3 py-2 sm:grid-cols-2 lg:hidden">
              <NavLinks items={staff ? [...NAV, ...STAFF_NAV] : NAV} pathname={pathname} current={isCurrent} roomy />
              <div className="sm:col-span-2"><BuiltBy className="px-2.5 pb-1 pt-3" /></div>
            </nav>
          ) : null}
        </header>
        <main id="main" className="w-full max-w-6xl flex-1 px-3 py-4 sm:px-4 sm:py-5 lg:px-6 print:max-w-none print:p-0">
          {children}
          <p className="mt-8 hidden text-center text-xs text-muted-foreground print:block">Planwise · Built by Wisp-tech</p>
        </main>
      </div>
    </div>
  );
}
