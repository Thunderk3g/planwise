"use client";

import type { ReactNode } from "react";

import { NavTabs } from "@/components/nav-tabs";
import { PageHeader } from "@/components/page";
import { useMe } from "@/components/session";
import { Alert } from "@/components/ui/alert";

const TABS = [
  { href: "/admin", label: "People", exact: true },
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
  if (!me.user.is_admin) return <Alert variant="info">Only Planwise admins can open this page.</Alert>;
  return (
    <>
      <PageHeader title="Admin" description="People, teams and the health of this Planwise server." className="mb-3 sm:mb-3" />
      <NavTabs label="Admin" tabs={TABS} className="mb-4" />
      {children}
    </>
  );
}
