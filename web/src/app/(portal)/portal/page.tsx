"use client";

import Link from "next/link";

import { Markdown } from "@/components/issue/bits";
import { EmptyState, ErrorState, Loading, PageHeader } from "@/components/page";
import { useDesks, useMyTickets } from "@/components/tickets/portal-data";
import { useMe } from "@/components/session";
import { buttonVariants } from "@/components/ui/button";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import type { PortalDesk } from "@/lib/types";

export default function PortalHomePage() {
  const me = useMe();
  const desks = useDesks();
  const open = useMyTickets("open");
  // Every open request, not only the ones on the first page of the list.
  const openCount = open.total ?? 0;

  return (
    <>
      <PageHeader
        title={`How can we help, ${me.user.display_name.split(/\s+/)[0]}?`}
        description="Choose the team and the kind of request. You can follow every request you raise under My tickets."
        actions={
          openCount ? (
            <Link href="/portal/tickets" className={buttonVariants({ variant: "outline" })}>
              {openCount} open request{openCount > 1 ? "s" : ""}
            </Link>
          ) : null
        }
      />
      {desks.isPending ? (
        <Loading />
      ) : desks.error ? (
        <ErrorState error={desks.error} />
      ) : desks.data.length === 0 ? (
        <EmptyState title="No help desks yet">
          No team takes requests through the portal yet. Ask your Planwise admin which team to contact.
        </EmptyState>
      ) : (
        <div className="grid gap-4 md:grid-cols-2">
          {desks.data.map((desk) => (
            <DeskCard key={desk.key} desk={desk} />
          ))}
        </div>
      )}
    </>
  );
}

function DeskCard({ desk }: { desk: PortalDesk }) {
  const headingId = `desk-${desk.key}`;
  return (
    <Card className="flex flex-col">
      <CardHeader>
        <CardTitle id={headingId}>{desk.name}</CardTitle>
        {desk.portal_intro_html ? <Markdown html={desk.portal_intro_html} className="text-sm text-muted-foreground" /> : null}
      </CardHeader>
      <CardContent className="flex-1">
        <ul aria-labelledby={headingId} className="flex flex-col divide-y rounded-md border">
          {desk.request_types.map((type) => (
            <li key={type.id}>
              <Link
                href={`/portal/new?desk=${encodeURIComponent(desk.key)}&type=${encodeURIComponent(type.id)}`}
                className="flex flex-col gap-0.5 px-3 py-2.5 hover:bg-accent focus-visible:bg-accent"
              >
                <span className="font-medium">{type.name}</span>
                {type.description ? <span className="text-sm text-muted-foreground">{type.description}</span> : null}
              </Link>
            </li>
          ))}
        </ul>
      </CardContent>
    </Card>
  );
}
