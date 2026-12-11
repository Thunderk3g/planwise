"use client";

import { useQuery } from "@tanstack/react-query";
import { CircleCheckBigIcon } from "lucide-react";

import { DueDate, IssueLink, PriorityLabel, RepeatIcon, StatusBadge, TypeIcon } from "@/components/issue/bits";
import { EmptyState, ErrorState, ListSkeleton, PageHeader, Section } from "@/components/page";
import { useMe } from "@/components/session";
import { Badge } from "@/components/ui/badge";
import { apiGet } from "@/lib/api";
import type { Issue, MyWork } from "@/lib/types";

const SECTIONS: { key: keyof MyWork; title: string; hint: string }[] = [
  { key: "overdue", title: "Overdue", hint: "Past their due date" },
  { key: "due_soon", title: "Due in the next 7 days", hint: "" },
  { key: "assigned", title: "Assigned to me", hint: "No due date, or due later" },
  { key: "reported", title: "I asked for", hint: "Open items you created that someone else is handling" },
];

export default function MyWorkPage() {
  const me = useMe();
  const work = useQuery({ queryKey: ["my-work"], queryFn: () => apiGet<MyWork>("/my-work"), refetchInterval: 60_000 });
  const first = me.user.display_name.split(" ")[0];
  return (
    <>
      <PageHeader title="My work" description={`Hello ${first}. Here is what needs you.`} />
      {work.isPending ? (
        <div className="grid gap-4 lg:grid-cols-2 2xl:grid-cols-3">
          <ListSkeleton rows={4} />
          <ListSkeleton rows={3} className="max-lg:hidden" />
        </div>
      ) : work.error && !work.data ? (
        <ErrorState error={work.error} onRetry={() => void work.refetch()} />
      ) : SECTIONS.every((s) => work.data[s.key].length === 0) ? (
        <EmptyState icon={<CircleCheckBigIcon />} title="Nothing needs you right now">
          Items assigned to you, or that you asked for, will show here. To ask a team for something, use the Create button at the top.
        </EmptyState>
      ) : (
        <div className="gap-4 lg:columns-2 2xl:columns-3">
          {SECTIONS.map((section) =>
            work.data[section.key].length ? (
              <Section
                key={section.key}
                id={`section-${section.key}`}
                className="mb-6 break-inside-avoid gap-2"
                title={
                  <>
                    {section.title}
                    <Badge variant={section.key === "overdue" ? "destructive" : "neutral"}>{work.data[section.key].length}</Badge>
                  </>
                }
                description={section.hint || undefined}
              >
                <ul className="flex flex-col divide-y rounded-lg border bg-card">
                  {work.data[section.key].map((issue) => (
                    <WorkItem key={issue.id} issue={issue} />
                  ))}
                </ul>
              </Section>
            ) : null,
          )}
        </div>
      )}
    </>
  );
}

function WorkItem({ issue }: { issue: Issue }) {
  return (
    <li className="flex flex-col gap-1 px-3 py-2.5">
      <div className="flex items-center gap-2 text-xs text-muted-foreground">
        <TypeIcon type={issue.type} />
        <IssueLink issueKey={issue.key} className="font-mono" />
        <RepeatIcon recurrence={issue.recurrence} />
        <span className="min-w-0 truncate">{issue.project.name}</span>
        <span className="ml-auto">
          <StatusBadge status={issue.status} />
        </span>
      </div>
      <IssueLink issueKey={issue.key} className="text-sm font-medium break-words">
        {issue.title}
      </IssueLink>
      <div className="flex flex-wrap items-center gap-x-3 gap-y-1 text-sm">
        <PriorityLabel priority={issue.priority} className="text-muted-foreground" />
        <DueDate due={issue.due_date} category={issue.status.category} />
      </div>
    </li>
  );
}
