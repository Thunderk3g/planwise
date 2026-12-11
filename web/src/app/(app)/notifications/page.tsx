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
            Everything Planwise has told you, newest first. Choose whether you also get email in{" "}
            <Link href="/settings" className="font-medium text-primary underline underline-offset-2">
              your settings
            </Link>
            .
          </>
        }
      />
      <div className="max-w-3xl">
        <NotificationList />
      </div>
    </>
  );
}
