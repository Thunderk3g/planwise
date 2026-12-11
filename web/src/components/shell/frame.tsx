"use client";

/**
 * The parts of a signed-in frame, on the shadcn Sidebar (web/UI.md, "The shell"):
 *
 *   <ShellFrame sidebar={<ShellSidebar brand=… footer=…><ShellNav groups=… /></ShellSidebar>}
 *               topBar={<ShellTopBar brand=… actions=…><ShellSearch /></ShellTopBar>}>
 *     {page}
 *   </ShellFrame>
 *
 * On a wide screen the menu is a column that folds to icons (the button in the top bar, or
 * Ctrl/Cmd+B; the choice is remembered in a cookie). Below 1024px it is a sheet that slides
 * in from the left. components/app-shell.tsx puts these together for the main app; another
 * shell (a requester portal) can reuse them with its own menu and top bar.
 */
import { LogOutIcon, SearchIcon, type LucideIcon } from "lucide-react";
import Link from "next/link";
import { usePathname, useRouter } from "next/navigation";
import { useEffect, useRef, useState, type ReactNode } from "react";

import { isActivePath, type NavGroup } from "@/components/shell/nav";
import { UserAvatar } from "@/components/user-avatar";
import { Button } from "@/components/ui/button";
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuLabel,
  DropdownMenuSeparator,
  DropdownMenuTrigger,
} from "@/components/ui/dropdown-menu";
import { Input } from "@/components/ui/input";
import {
  Sidebar,
  SidebarContent,
  SidebarFooter,
  SidebarGroup,
  SidebarGroupContent,
  SidebarGroupLabel,
  SidebarHeader,
  SidebarInset,
  SidebarMenu,
  SidebarMenuButton,
  SidebarMenuItem,
  SidebarProvider,
  SidebarRail,
  SidebarTrigger,
  useSidebar,
} from "@/components/ui/sidebar";
import { cn } from "@/lib/utils";

/** The outer frame: skip link, the menu, and the column with the top bar and the page. */
export function ShellFrame({
  sidebar,
  topBar,
  banner,
  children,
  footer,
  defaultSidebarOpen = true,
}: {
  sidebar: ReactNode;
  topBar: ReactNode;
  /** A full-width notice between the top bar and the page (system status). */
  banner?: ReactNode;
  children: ReactNode;
  /** Shown under the page content, inside <main> (the printed credit). */
  footer?: ReactNode;
  /** From the cookie the Sidebar writes, read on the server, so the menu does not jump. */
  defaultSidebarOpen?: boolean;
}) {
  return (
    <SidebarProvider defaultOpen={defaultSidebarOpen}>
      <a
        href="#main"
        className="sr-only focus:not-sr-only focus:absolute focus:top-2 focus:left-2 focus:z-50 focus:rounded-md focus:border focus:bg-card focus:px-3 focus:py-2 focus:shadow-md"
      >
        Skip to content
      </a>
      <CloseOnNavigate />
      {sidebar}
      <SidebarInset>
        {topBar}
        {banner}
        <main id="main" tabIndex={-1} className="mx-auto w-full max-w-[120rem] flex-1 px-3 py-4 outline-none sm:px-4 sm:py-5 lg:px-6 print:max-w-none print:p-0">
          {children}
          {footer}
        </main>
      </SidebarInset>
    </SidebarProvider>
  );
}

/**
 * Closes the phone menu after going somewhere. It lives in the frame, not in the menu: the
 * menu's content is only mounted while the sheet is open, and must not close it on opening.
 */
function CloseOnNavigate() {
  const pathname = usePathname();
  const { setOpenMobile } = useSidebar();
  const last = useRef(pathname);
  useEffect(() => {
    if (last.current === pathname) return;
    last.current = pathname;
    setOpenMobile(false);
  }, [pathname, setOpenMobile]);
  return null;
}

/** The menu column: the product name on top, the groups, and a footer (the credit). */
export function ShellSidebar({ brand, children, footer }: { brand: ReactNode; children: ReactNode; footer?: ReactNode }) {
  return (
    <Sidebar collapsible="icon">
      <SidebarHeader className="h-14 justify-center px-3 group-data-[collapsible=icon]:px-2">{brand}</SidebarHeader>
      <SidebarContent className="gap-0">{children}</SidebarContent>
      {footer ? <SidebarFooter>{footer}</SidebarFooter> : null}
      <SidebarRail />
    </Sidebar>
  );
}

/** The product name as a link home. Folded to icons, only the tile with its first letter shows. */
export function ShellBrand({ name, href = "/", className }: { name: string; href?: string; className?: string }) {
  return (
    <Link href={href} className={cn("flex items-center gap-2 rounded-md text-lg font-bold tracking-tight outline-none focus-visible:ring-[3px] focus-visible:ring-ring/50", className)}>
      <span aria-hidden className="flex size-8 shrink-0 items-center justify-center rounded-md bg-primary text-base text-primary-foreground">
        {name.slice(0, 1)}
      </span>
      <span className="group-data-[collapsible=icon]:hidden">{name}</span>
    </Link>
  );
}

const MENU_BUTTON = "text-muted-foreground max-lg:h-11 max-lg:text-base [&>svg]:size-[18px]";

/**
 * The groups of places. Each link is the current one (aria-current="page") on its own paths;
 * `isCurrent` lets a shell decide that itself when its places do not nest by path (the help
 * portal: a ticket at /portal/t/KEY belongs to "My tickets").
 */
export function ShellNav({
  groups,
  label = "Main",
  isCurrent,
}: {
  groups: NavGroup[];
  label?: string;
  isCurrent?: (pathname: string, href: string) => boolean;
}) {
  const pathname = usePathname();
  return (
    <nav aria-label={label}>
      {groups.map((group) => (
        <SidebarGroup key={group.id}>
          {group.label ? <SidebarGroupLabel>{group.label}</SidebarGroupLabel> : null}
          <SidebarGroupContent>
            <SidebarMenu>
              {group.items.map((item) => {
                const active = isCurrent ? isCurrent(pathname, item.href) : isActivePath(pathname, item.href, item.exact);
                const Icon = item.icon;
                return (
                  <SidebarMenuItem key={item.href}>
                    <SidebarMenuButton asChild isActive={active} tooltip={item.label} className={MENU_BUTTON}>
                      <Link href={item.href} aria-current={active ? "page" : undefined}>
                        <Icon aria-hidden />
                        <span>{item.label}</span>
                      </Link>
                    </SidebarMenuButton>
                  </SidebarMenuItem>
                );
              })}
            </SidebarMenu>
          </SidebarGroupContent>
        </SidebarGroup>
      ))}
    </nav>
  );
}

/**
 * A group of links that comes from data (the person's projects). `leading` is the small
 * picture before each name; `footer` is a last line such as "All 12 projects".
 */
export function ShellNavList({
  label,
  items,
  footer,
}: {
  label: string;
  items: { href: string; label: string; leading: ReactNode; active: boolean }[];
  footer?: ReactNode;
}) {
  if (!items.length) return null;
  return (
    <nav aria-label={label}>
      <SidebarGroup>
        <SidebarGroupLabel asChild>
          <h2>{label}</h2>
        </SidebarGroupLabel>
        <SidebarGroupContent>
          <SidebarMenu>
            {items.map((item) => (
              <SidebarMenuItem key={item.href}>
                <SidebarMenuButton asChild isActive={item.active} tooltip={item.label} className={cn(MENU_BUTTON, "group-data-[collapsible=icon]:p-1.5!")}>
                  <Link href={item.href} aria-current={item.active ? "true" : undefined}>
                    {item.leading}
                    <span>{item.label}</span>
                  </Link>
                </SidebarMenuButton>
              </SidebarMenuItem>
            ))}
            {footer ? <SidebarMenuItem className="group-data-[collapsible=icon]:hidden">{footer}</SidebarMenuItem> : null}
          </SidebarMenu>
        </SidebarGroupContent>
      </SidebarGroup>
    </nav>
  );
}

/**
 * The slim bar on top of every page: the menu button, the product name on small screens,
 * whatever goes in the middle (search), and the actions on the right.
 */
export function ShellTopBar({ brand, children, actions }: { brand?: ReactNode; children?: ReactNode; actions?: ReactNode }) {
  return (
    <header className="sticky top-0 z-30 border-b bg-card/95 backdrop-blur print:hidden">
      <div className="flex h-14 items-center gap-1.5 px-3 sm:gap-3 sm:px-4 lg:px-6">
        <SidebarTrigger className="size-9 shrink-0 lg:-ml-2" />
        {brand ? <div className="lg:hidden">{brand}</div> : null}
        {children}
        <div className="ml-auto flex items-center gap-1.5 sm:gap-2">{actions}</div>
      </div>
    </header>
  );
}

const NEPALI_DIGITS = "०१२३४५६७८९";

/**
 * Quick search. Enter searches; an item key (MKT-42, mkt-४२) opens the item directly
 * (architecture.md 7). On a phone it is a button that opens the Search page.
 */
export function ShellSearch({ searchPath = "/search" }: { searchPath?: string }) {
  const router = useRouter();
  const [text, setText] = useState("");
  return (
    <>
      <form
        role="search"
        className="hidden min-w-0 flex-1 sm:block"
        onSubmit={(event) => {
          event.preventDefault();
          const query = text.trim();
          if (!query) return;
          const digits = query.replace(/[०-९]/g, (d) => String(NEPALI_DIGITS.indexOf(d)));
          const key = /^([A-Za-z][A-Za-z0-9]{1,9})-(\d{1,9})$/.exec(digits);
          setText("");
          router.push(key ? `/i/${key[1].toUpperCase()}-${key[2]}` : `${searchPath}?q=${encodeURIComponent(query)}`);
        }}
      >
        <label htmlFor="header-search" className="sr-only">
          Quick search (words or an item key)
        </label>
        <div className="relative max-w-sm">
          <SearchIcon aria-hidden className="pointer-events-none absolute top-1/2 left-2.5 size-4 -translate-y-1/2 text-muted-foreground" />
          <Input id="header-search" type="search" value={text} onChange={(e) => setText(e.target.value)} placeholder="Search, or type an item key" className="bg-background pl-8" />
        </div>
      </form>
      <Button asChild variant="ghost" size="icon" className="ml-auto sm:hidden">
        <Link href={searchPath} aria-label="Open search">
          <SearchIcon aria-hidden />
        </Link>
      </Button>
    </>
  );
}

export type UserMenuItem = { label: string; href: string; icon?: LucideIcon };

/** The person's avatar; it opens their name and email, their own pages, and Sign out. */
export function ShellUserMenu({ name, email, items, onSignOut }: { name: string; email: string; items: UserMenuItem[]; onSignOut: () => void }) {
  return (
    <DropdownMenu>
      <DropdownMenuTrigger asChild>
        <Button variant="ghost" size="icon" aria-label={`Account: ${name}`} className="rounded-full">
          <UserAvatar name={name} size="default" />
        </Button>
      </DropdownMenuTrigger>
      <DropdownMenuContent align="end" className="w-60">
        <DropdownMenuLabel className="flex flex-col gap-0.5">
          <span className="truncate font-medium">{name}</span>
          <span className="truncate text-xs font-normal text-muted-foreground">{email}</span>
        </DropdownMenuLabel>
        <DropdownMenuSeparator />
        {items.map((item) => {
          const Icon = item.icon;
          return (
            <DropdownMenuItem key={item.href} asChild>
              <Link href={item.href}>
                {Icon ? <Icon aria-hidden /> : null}
                {item.label}
              </Link>
            </DropdownMenuItem>
          );
        })}
        {items.length ? <DropdownMenuSeparator /> : null}
        <DropdownMenuItem onSelect={onSignOut}>
          <LogOutIcon aria-hidden />
          Sign out
        </DropdownMenuItem>
      </DropdownMenuContent>
    </DropdownMenu>
  );
}
