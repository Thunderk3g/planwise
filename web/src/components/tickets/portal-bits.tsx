import { ChevronRightIcon, MessageCircleQuestionIcon } from "lucide-react";
import Link from "next/link";

import type { PortalDesk } from "@/lib/types";

/**
 * A desk's kinds of request as cards to choose from: the name, a line that says when to pick
 * it, and the whole card is the link to the form. `labelledBy` is the id of the heading that
 * names the desk, so the list is announced as "IT help desk, list, 3 items".
 */
export function RequestTypeCards({ desk, labelledBy }: { desk: PortalDesk; labelledBy?: string }) {
  return (
    <ul
      aria-labelledby={labelledBy}
      aria-label={labelledBy ? undefined : `What ${desk.name} can help with`}
      className="grid gap-3 sm:grid-cols-2 xl:grid-cols-3"
    >
      {desk.request_types.map((type) => (
        <li key={type.id} className="flex min-w-0">
          <Link
            href={`/portal/new?desk=${encodeURIComponent(desk.key)}&type=${encodeURIComponent(type.id)}`}
            className="group flex w-full min-w-0 items-start gap-3 rounded-lg border bg-card p-4 shadow-xs outline-none hover:border-primary hover:bg-accent focus-visible:border-ring focus-visible:ring-[3px] focus-visible:ring-ring/50"
          >
            <span aria-hidden className="flex size-9 shrink-0 items-center justify-center rounded-md bg-selected text-selected-foreground">
              <MessageCircleQuestionIcon className="size-5" />
            </span>
            <span className="flex min-w-0 flex-1 flex-col gap-0.5">
              <span className="leading-snug font-semibold break-words">{type.name}</span>
              {type.description ? <span className="text-sm break-words text-muted-foreground">{type.description}</span> : null}
            </span>
            <ChevronRightIcon aria-hidden className="mt-0.5 size-4 shrink-0 text-muted-foreground group-hover:text-foreground" />
          </Link>
        </li>
      ))}
    </ul>
  );
}
