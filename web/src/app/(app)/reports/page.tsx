import { ChevronRightIcon, ClockIcon, FolderKanbanIcon, LayoutListIcon } from "lucide-react";
import Link from "next/link";

import { PageHeader } from "@/components/page";

const REPORTS = [
  {
    href: "/reports/status",
    title: "Project status",
    text: "One project: how complete it is phase by phase, what is overdue, open bugs, and the hours people logged in the period.",
    icon: FolderKanbanIcon,
  },
  {
    href: "/reports/time",
    title: "Time by person",
    text: "Hours logged in a period by person and by project, and every entry: who worked on which task, for how long, and on what date.",
    icon: ClockIcon,
  },
  {
    href: "/reports/projects",
    title: "All projects",
    text: "Every project you can see on one page: completion, overdue tasks, open bugs and hours.",
    icon: LayoutListIcon,
  },
];

export default function ReportsPage() {
  return (
    <>
      <PageHeader
        title="Reports"
        description="Choose a report and a period, then print it or save it as a PDF from the browser's print window. Project admins can also download it as a CSV file."
      />
      <ul className="grid gap-3 sm:gap-4 md:grid-cols-3">
        {REPORTS.map((report) => (
          <li key={report.href}>
            <Link
              href={report.href}
              className="group flex h-full flex-col gap-2 rounded-lg border bg-card p-4 shadow-xs outline-none transition-colors hover:border-ring focus-visible:border-ring focus-visible:ring-[3px] focus-visible:ring-ring/50"
            >
              <span className="flex items-center gap-2.5">
                <span aria-hidden className="flex size-8 shrink-0 items-center justify-center rounded-md bg-selected text-selected-foreground">
                  <report.icon className="size-4" />
                </span>
                <h2 className="text-base leading-tight font-semibold">{report.title}</h2>
                <ChevronRightIcon aria-hidden className="ml-auto size-4 text-muted-foreground transition-transform group-hover:translate-x-0.5" />
              </span>
              <p className="text-sm text-muted-foreground">{report.text}</p>
            </Link>
          </li>
        ))}
      </ul>
    </>
  );
}
