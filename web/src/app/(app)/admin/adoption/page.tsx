"use client";

import { useQuery } from "@tanstack/react-query";
import { DownloadIcon, FolderKanbanIcon } from "lucide-react";
import Link from "next/link";

import { DataTable, type Column } from "@/components/data-table";
import { EmptyState, ErrorState, PageSkeleton, Section, StatStrip, TableSkeleton } from "@/components/page";
import { Button } from "@/components/ui/button";
import { apiGet } from "@/lib/api";
import { formatDueDate } from "@/lib/format";

type Adoption = {
  projects: {
    project: { key: string; name: string };
    members: number;
    active_last_7_days: number;
    active_share: number;
    weeks: { week_ending: string; created: number; closed: number }[];
  }[];
  feedback: { use_cases_closed: number; use_cases_open: number; missing_open: number } | null;
};
type Row = Adoption["projects"][number];

export default function AdoptionPage() {
  const data = useQuery({ queryKey: ["admin", "adoption"], queryFn: () => apiGet<Adoption>("/admin/adoption") });
  if (data.isPending) {
    return (
      <PageSkeleton>
        <TableSkeleton rows={6} columns={5} />
      </PageSkeleton>
    );
  }
  if (data.error) return <ErrorState error={data.error} onRetry={() => void data.refetch()} />;
  const weeks = data.data.projects[0]?.weeks ?? [];
  const columns: Column<Row>[] = [
    {
      key: "project",
      header: "Project",
      rowHeader: true,
      sortValue: (row) => row.project.name,
      cell: (row) => (
        <Link href={`/p/${row.project.key}`} className="font-medium text-primary hover:underline">
          {row.project.name}
        </Link>
      ),
    },
    {
      key: "active",
      header: "Active this week",
      sortValue: (row) => row.active_share,
      cell: (row) => (
        <span className="whitespace-nowrap">
          {row.active_last_7_days} of {row.members} <span className="text-muted-foreground">({Math.round(row.active_share * 100)}%)</span>
        </span>
      ),
    },
    // One column per week, oldest first. A phone shows the two above; the weeks need a wider screen.
    ...weeks.map(
      (week, index): Column<Row> => ({
        key: week.week_ending,
        header: `Week to ${formatDueDate(week.week_ending, false)}`,
        align: "right",
        hideBelow: "md",
        cell: (row) => {
          const cell = row.weeks[index];
          return cell ? (
            <>
              {cell.created} <span className="text-muted-foreground">/</span> {cell.closed}
            </>
          ) : null;
        },
      }),
    ),
  ];
  return (
    <div className="flex min-w-0 flex-col gap-6">
      {data.data.feedback ? (
        <Section
          title="Use cases in the feedback project"
          description="What teams asked Planwise to do for them, and how much of it works today."
          actions={
            <Button variant="outline" size="sm" asChild>
              <Link href="/p/FEED">Open the feedback project</Link>
            </Button>
          }
        >
          <StatStrip
            stats={[
              { label: "Working in Planwise", value: data.data.feedback.use_cases_closed },
              { label: "Still open", value: data.data.feedback.use_cases_open },
              { label: "Open “Something's missing” requests", value: data.data.feedback.missing_open },
            ]}
          />
        </Section>
      ) : null}
      <Section
        title="Use by project"
        description={
          <>
            Active means the person changed something in Planwise in the last 7 days.
            <span className="hidden md:inline"> Each week shows items created / items finished.</span> Nothing here leaves the server.
          </>
        }
      >
        <DataTable
          caption="For each project: how many members were active this week, and items created and finished in each of the last weeks"
          columns={columns}
          rows={data.data.projects}
          rowKey={(row) => row.project.key}
          empty={
            <EmptyState compact headingLevel="h3" icon={<FolderKanbanIcon />} title="No projects yet">
              Once teams work in projects, this shows how many people use each one.
            </EmptyState>
          }
        />
      </Section>
      <Section title="Export everything" description="Every item in every project as one spreadsheet file, for a backup of your own or for analysis.">
        <div>
          <Button variant="outline" asChild>
            <a href="/api/v1/admin/export.csv" download>
              <DownloadIcon aria-hidden />
              Download all items (CSV)
            </a>
          </Button>
        </div>
      </Section>
    </div>
  );
}
