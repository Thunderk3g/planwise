"use client";

import { useQuery } from "@tanstack/react-query";

import { DueDate, IssueLink, PriorityIcon, RepeatIcon, StatusBadge, TypeIcon } from "@/components/issue/bits";
import { EmptyState, ErrorState, Loading, PageHeader } from "@/components/page";
import { useMe } from "@/components/session";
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
        <Loading />
      ) : work.error && !work.data ? (
        <ErrorState error={work.error} />
      ) : SECTIONS.every((s) => work.data[s.key].length === 0) ? (
        <EmptyState title="Nothing needs you right now">
          Items assigned to you, or that you asked for, will show here. Use the Create button to ask a team for something.
        </EmptyState>
      ) : (
        <div className="gap-4 lg:columns-2 2xl:columns-3">
          {SECTIONS.map((section) =>
            work.data[section.key].length ? (
              <section key={section.key} aria-labelledby={`section-${section.key}`} className="mb-4 flex break-inside-avoid flex-col gap-2">
                <h2 id={`section-${section.key}`} className="text-lg font-semibold">
                  {section.title} <span className="text-sm font-normal text-muted-foreground">({work.data[section.key].length})</span>
                </h2>
                {section.hint ? <p className="text-sm text-muted-foreground">{section.hint}</p> : null}
                <ul className="flex flex-col divide-y rounded-lg border bg-card">
                  {work.data[section.key].map((issue) => (
                    <WorkItem key={issue.id} issue={issue} />
                  ))}
                </ul>
              </section>
            ) : null,
          )}
        </div>
      )}
    </>
  );
}

function WorkItem({ issue }: { issue: Issue }) {
  return (
    <li className="flex flex-col gap-1 px-3 py-2">
      <div className="flex items-center gap-2 text-sm">
        <TypeIcon type={issue.type} />
        <IssueLink issueKey={issue.key} className="font-mono text-muted-foreground" />
        <RepeatIcon recurrence={issue.recurrence} />
        <span className="text-muted-foreground">{issue.project.name}</span>
        <span className="ml-auto">
          <StatusBadge status={issue.status} />
        </span>
      </div>
      <IssueLink issueKey={issue.key} className="font-medium">
        {issue.title}
      </IssueLink>
      <div className="flex items-center gap-3 text-sm">
        <PriorityIcon priority={issue.priority} />
        <DueDate due={issue.due_date} category={issue.status.category} />
      </div>
    </li>
  );
}
