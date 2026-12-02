"use client";

import Link from "next/link";

import { NotificationList } from "@/components/bell";
import { PageHeader } from "@/components/page";

export default function NotificationsPage() {
  return (
    <>
      <PageHeader
        title="Notifications"
        description={
          <>
            Choose whether you also get email in <Link href="/settings" className="underline">your settings</Link>.
          </>
        }
      />
      <NotificationList />
    </>
  );
}
