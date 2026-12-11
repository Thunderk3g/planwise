"use client";

import Link from "next/link";
import { usePathname } from "next/navigation";
import type { ReactNode } from "react";

import { UserMenu } from "@/components/app-shell";
import { Bell } from "@/components/bell";
import { useMe } from "@/components/session";
import { cn } from "@/lib/utils";

const NAV = [
  { href: "/portal", label: "Get help" },
  { href: "/portal/tickets", label: "My tickets" },
];

function isActive(pathname: string, href: string) {
  if (href === "/portal") return pathname === "/portal" || pathname.startsWith("/portal/new");
  return pathname === href || pathname.startsWith(`${href}/`) || (href === "/portal/tickets" && pathname.startsWith("/portal/t/"));
}

/** The help portal's frame: simpler than the app, for everyone who raises a request. */
export function PortalShell({ children }: { children: ReactNode }) {
  const me = useMe();
  const pathname = usePathname();
  const staff = me.user.account_type !== "requester";
  const links = staff
    ? [
        { href: "/", label: "Back to Planwise" },
        { href: "/settings", label: "Your settings" },
      ]
    : [{ href: "/portal/notifications", label: "Notifications" }];

  return (
    <div className="flex min-h-dvh flex-col">
      <a
        href="#main"
        className="sr-only focus:not-sr-only focus:absolute focus:left-2 focus:top-2 focus:z-50 focus:rounded focus:bg-background focus:px-3 focus:py-2"
      >
        Skip to content
      </a>
      <header className="sticky top-0 z-30 border-b bg-background/95 backdrop-blur">
        <div className="mx-auto flex h-14 max-w-5xl items-center gap-3 px-3 sm:px-4">
          <Link href="/portal" className="font-bold tracking-tight">
            Help portal
          </Link>
          <nav aria-label="Help portal" className="flex items-center gap-1">
            {NAV.map((item) => (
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
            {staff ? (
              <Link href="/" className="hidden rounded-md px-3 py-2 text-sm text-muted-foreground hover:bg-accent hover:text-foreground sm:block">
                Planwise
              </Link>
            ) : null}
            <Bell allHref="/portal/notifications" />
            <UserMenu links={links} />
          </div>
        </div>
      </header>
      <main id="main" className="mx-auto w-full max-w-5xl flex-1 px-3 py-6 sm:px-4">
        {children}
      </main>
    </div>
  );
}
