"use client";

import Link from "next/link";
import { usePathname } from "next/navigation";
import type { ReactNode } from "react";

import { PageHeader } from "@/components/page";
import { useMe } from "@/components/session";
import { Alert } from "@/components/ui/alert";
import { cn } from "@/lib/utils";

const TABS = [
  { href: "/admin", label: "People" },
  { href: "/admin/teams", label: "Teams" },
  { href: "/admin/clients", label: "Clients" },
  { href: "/admin/ai", label: "Meetings and AI" },
  { href: "/admin/adoption", label: "Adoption" },
  { href: "/admin/status", label: "Status" },
  { href: "/admin/activity", label: "Activity log" },
  { href: "/admin/audit", label: "Audit trail" },
];

export default function AdminLayout({ children }: { children: ReactNode }) {
  const me = useMe();
  const pathname = usePathname();
  if (!me.user.is_admin) return <Alert tone="info">Only Planwise admins can open this page.</Alert>;
  return (
    <>
      <PageHeader title="Admin" />
      <nav aria-label="Admin" className="-mx-1 mb-4 flex gap-1 overflow-x-auto border-b">
        {TABS.map((tab) => {
          const active = tab.href === "/admin" ? pathname === "/admin" : pathname.startsWith(tab.href);
          return (
            <Link
              key={tab.href}
              href={tab.href}
              aria-current={active ? "page" : undefined}
              className={cn(
                "whitespace-nowrap border-b-2 border-transparent px-3 py-2 text-sm text-muted-foreground hover:text-foreground",
                active && "border-primary font-medium text-foreground",
              )}
            >
              {tab.label}
            </Link>
          );
        })}
      </nav>
      {children}
    </>
  );
}
