"use client";

import { NotificationList } from "@/components/bell";
import { PageHeader } from "@/components/page";

export default function PortalNotificationsPage() {
  return (
    <>
      <PageHeader title="Notifications" description="Replies and updates on the requests you raised." />
      <NotificationList />
    </>
  );
}
