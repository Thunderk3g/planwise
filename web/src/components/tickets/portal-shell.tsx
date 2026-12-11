"use client";

import { ArrowLeftIcon, BellIcon, LifeBuoyIcon, PlusIcon, SettingsIcon, TicketIcon } from "lucide-react";
import Link from "next/link";
import { usePathname } from "next/navigation";
import type { ReactNode } from "react";

import { SidebarCredit } from "@/components/app-shell";
import { Bell } from "@/components/bell";
import { useMe, useSignOut } from "@/components/session";
import { ShellBrand, ShellFrame, ShellNav, ShellSidebar, ShellTopBar, ShellUserMenu } from "@/components/shell/frame";
import type { NavGroup } from "@/components/shell/nav";
import { Button } from "@/components/ui/button";

const NAV: NavGroup[] = [
  {
    id: "portal",
    label: "Help portal",
    items: [
      { href: "/portal", label: "Get help", icon: LifeBuoyIcon },
      { href: "/portal/tickets", label: "My tickets", icon: TicketIcon },
    ],
  },
];
/** People who only use the portal change their password and email updates here. */
const REQUESTER_NAV: NavGroup[] = [
  ...NAV,
  { id: "account", label: "Your account", items: [{ href: "/portal/settings", label: "Your settings", icon: SettingsIcon }] },
];
/** Staff also get the way back to the app they came from (their settings are there). */
const STAFF_NAV: NavGroup[] = [
  ...NAV,
  { id: "work", label: "Your work", items: [{ href: "/", label: "Back to Planwise", icon: ArrowLeftIcon }] },
];

function isCurrent(pathname: string, href: string) {
  if (href === "/portal") return pathname === "/portal" || pathname.startsWith("/portal/new");
  if (href === "/portal/tickets") return pathname.startsWith("/portal/tickets") || pathname.startsWith("/portal/t/");
  if (href === "/portal/settings") return pathname.startsWith("/portal/settings");
  return false;
}

/**
 * The help portal's frame, for everyone who raises a request. It is the app's frame
 * (components/shell/) made simpler: the same side menu and top bar, with two places, no
 * search and no projects.
 */
export function PortalShell({ children, defaultSidebarOpen = true }: { children: ReactNode; defaultSidebarOpen?: boolean }) {
  const me = useMe();
  const signOut = useSignOut();
  const pathname = usePathname();
  const staff = me.user.account_type !== "requester";

  return (
    <ShellFrame
      defaultSidebarOpen={defaultSidebarOpen}
      sidebar={
        <ShellSidebar brand={<ShellBrand name="Planwise" href="/portal" />} footer={<SidebarCredit />}>
          <ShellNav groups={staff ? STAFF_NAV : REQUESTER_NAV} label="Help portal" isCurrent={isCurrent} />
        </ShellSidebar>
      }
      topBar={
        <ShellTopBar
          brand={
            <Link href="/portal" className="font-bold tracking-tight">
              Planwise
            </Link>
          }
          actions={
            <>
              {pathname === "/portal" || pathname.startsWith("/portal/new") ? null : (
                <Button asChild>
                  <Link href="/portal">
                    <PlusIcon aria-hidden />
                    New request
                  </Link>
                </Button>
              )}
              <Bell allHref="/portal/notifications" />
              <ShellUserMenu
                name={me.user.display_name}
                email={me.user.email}
                items={
                  staff
                    ? [{ href: "/settings", label: "Your settings", icon: SettingsIcon }]
                    : [
                        { href: "/portal/settings", label: "Your settings", icon: SettingsIcon },
                        { href: "/portal/notifications", label: "Notifications", icon: BellIcon },
                      ]
                }
                onSignOut={() => void signOut()}
              />
            </>
          }
        >
          <span className="hidden text-sm text-muted-foreground min-[420px]:inline lg:text-base lg:font-semibold lg:text-foreground">Help portal</span>
        </ShellTopBar>
      }
      footer={<p className="mt-8 hidden text-center text-xs text-muted-foreground print:block">Planwise · Built by Wisp-tech</p>}
    >
      <div className="max-w-6xl print:max-w-none">{children}</div>
    </ShellFrame>
  );
}
