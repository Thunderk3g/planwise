"use client";

/**
 * The frame of every signed-in page for the people who do the work: the menu on the left
 * (places, then the reader's projects), and a slim top bar with search, Create, the bell,
 * reminder alerts and the account menu. It is put together from the reusable parts in
 * components/shell/; the menu itself is the NAV data below.
 */
import { useQuery } from "@tanstack/react-query";
import {
  BellIcon,
  CalendarDaysIcon,
  ChartColumnIcon,
  CircleCheckBigIcon,
  ClockIcon,
  FolderKanbanIcon,
  HeadsetIcon,
  HouseIcon,
  LifeBuoyIcon,
  SearchIcon,
  SettingsIcon,
  SlidersHorizontalIcon,
  TriangleAlertIcon,
} from "lucide-react";
import Link from "next/link";
import { usePathname } from "next/navigation";
import type { ReactNode } from "react";

import { Bell } from "@/components/bell";
import { BuiltBy } from "@/components/brand";
import { ProjectAvatar } from "@/components/project/avatar";
import { ReminderAlerts } from "@/components/reminder-alerts";
import { useMe, useSignOut } from "@/components/session";
import { ShellBrand, ShellFrame, ShellNav, ShellNavList, ShellSearch, ShellSidebar, ShellTopBar, ShellUserMenu } from "@/components/shell/frame";
import { visibleNav, type NavGroup, type NavItem } from "@/components/shell/nav";
import { SidebarMenuButton, useSidebar } from "@/components/ui/sidebar";
import { apiGet } from "@/lib/api";
import type { Project, StatusCheck } from "@/lib/types";
import { cn } from "@/lib/utils";

export type { NavGroup, NavItem };

/**
 * The side menu, in order. To add a place, add a line to a group (or a new group); mark it
 * `adminOnly` for Planwise admins or `staffOnly` to keep it from requesters.
 */
export const NAV: NavGroup[] = [
  {
    id: "work",
    items: [
      { href: "/", label: "Home", icon: HouseIcon },
      { href: "/my-work", label: "My work", icon: CircleCheckBigIcon },
      { href: "/projects", label: "Projects", icon: FolderKanbanIcon },
      { href: "/search", label: "Search", icon: SearchIcon },
    ],
  },
  {
    id: "time",
    label: "Time and reports",
    items: [
      { href: "/timesheet", label: "Timesheet", icon: ClockIcon },
      { href: "/calendar", label: "Calendar", icon: CalendarDaysIcon },
      { href: "/reports", label: "Reports", icon: ChartColumnIcon },
    ],
  },
  {
    id: "help-desk",
    label: "Help desk",
    items: [
      { href: "/support", label: "Support", icon: HeadsetIcon, staffOnly: true },
      { href: "/portal", label: "Help portal", icon: LifeBuoyIcon },
    ],
  },
  {
    id: "admin",
    label: "Administration",
    items: [{ href: "/admin", label: "Admin", icon: SlidersHorizontalIcon, adminOnly: true }],
  },
];

/** The projects the person can see, for one-click switching from any screen. */
function SideProjects() {
  const pathname = usePathname();
  const projects = useQuery({
    queryKey: ["projects", { archived: false }],
    queryFn: () => apiGet<Project[]>("/projects"),
    staleTime: 60_000,
  });
  const list = projects.data ?? [];
  const shown = list.slice(0, 8);
  return (
    <ShellNavList
      label="Your projects"
      items={shown.map((project) => ({
        href: `/p/${project.key}`,
        label: project.name,
        leading: <ProjectAvatar projectKey={project.key} className="size-5 text-[10px]" />,
        active: pathname === `/p/${project.key}` || pathname.startsWith(`/p/${project.key}/`),
      }))}
      footer={
        list.length > shown.length ? (
          <SidebarMenuButton asChild className="text-muted-foreground underline max-lg:h-11 max-lg:text-base">
            <Link href="/projects">All {list.length} projects</Link>
          </SidebarMenuButton>
        ) : null
      }
    />
  );
}

/** The credit under the menu. Folded to icons, the logo stays and the words are read out. */
export function SidebarCredit() {
  const { isMobile } = useSidebar();
  if (isMobile) return <BuiltBy className="px-2.5 pb-1 pt-3" />;
  return <BuiltBy className="mt-auto shrink-0 px-1 py-1 group-data-[collapsible=icon]:[&>span]:sr-only" />;
}

export function AppShell({
  children,
  actions,
  nav = NAV,
  defaultSidebarOpen = true,
}: {
  children: ReactNode;
  /** Buttons for the top bar, before the bell (the Create button). */
  actions?: ReactNode;
  nav?: NavGroup[];
  defaultSidebarOpen?: boolean;
}) {
  const me = useMe();
  const signOut = useSignOut();
  // Requesters (portal-only accounts) never see the staffOnly places; the (app) layout sends
  // them to the help portal before this frame is shown at all.
  const groups = visibleNav(nav, { isAdmin: me.user.is_admin, isStaff: me.user.account_type !== "requester" });

  return (
    <ShellFrame
      defaultSidebarOpen={defaultSidebarOpen}
      sidebar={
        <ShellSidebar brand={<ShellBrand name="Planwise" />} footer={<SidebarCredit />}>
          <ShellNav groups={groups} />
          <SideProjects />
        </ShellSidebar>
      }
      topBar={
        <ShellTopBar
          brand={
            <Link href="/" className="font-bold tracking-tight">
              Planwise
            </Link>
          }
          actions={
            <>
              {actions}
              <Bell />
              <ReminderAlerts />
              <ShellUserMenu
                name={me.user.display_name}
                email={me.user.email}
                items={[
                  { href: "/settings", label: "Your settings", icon: SettingsIcon },
                  { href: "/notifications", label: "Notifications", icon: BellIcon },
                ]}
                onSignOut={() => void signOut()}
              />
            </>
          }
        >
          <ShellSearch />
        </ShellTopBar>
      }
      banner={
        <>
          <LicenceBanner />
          {me.user.is_admin ? <AdminBanner /> : null}
        </>
      }
      footer={<p className="mt-8 hidden text-center text-xs text-muted-foreground print:block">Planwise · Built by Wisp-tech</p>}
    >
      {children}
    </ShellFrame>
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
  const expired = licence.expired;
  if (!expired && !(licence.ending_soon && me.user.is_admin)) return null;
  return (
    <div
      role="status"
      className={cn(
        "flex flex-wrap items-center justify-center gap-x-2 gap-y-1 border-b px-4 py-2 text-center text-sm print:hidden",
        expired ? "bg-destructive/15" : "bg-warning/15",
      )}
    >
      <TriangleAlertIcon aria-hidden className={cn("size-4 shrink-0", expired ? "text-destructive" : "text-warning")} />
      {expired ? (
        <span>
          <strong>The Planwise licence ended on {end}.</strong> Planwise is read-only: you can view and export your work, but
          not change anything. {me.user.is_admin ? "Ask Wisp-tech to renew the licence." : "Ask your Planwise admin about renewing it."}
        </span>
      ) : (
        <span>
          The Planwise licence ends on <strong>{end}</strong>, in {licence.days_left} {licence.days_left === 1 ? "day" : "days"}.
          After that Planwise becomes read-only. Ask Wisp-tech to renew it.
        </span>
      )}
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
  // The licence has its own banner (LicenceBanner).
  const problems = (data?.checks ?? []).filter((check) => check.level !== "ok" && check.key !== "licence");
  if (!data || !problems.length) return null;
  const critical = problems.some((check) => check.level === "critical");
  return (
    <div
      role="status"
      className={cn(
        "flex flex-wrap items-center justify-center gap-x-2 gap-y-1 border-b px-4 py-2 text-center text-sm print:hidden",
        critical ? "bg-destructive/15" : "bg-warning/15",
      )}
    >
      <TriangleAlertIcon aria-hidden className={cn("size-4 shrink-0", critical ? "text-destructive" : "text-warning")} />
      <span>Needs attention: {problems.map((p) => p.title).join(", ")}.</span>
      <Link href="/admin/status" className="font-medium underline underline-offset-2">
        Open the status page
      </Link>
    </div>
  );
}
