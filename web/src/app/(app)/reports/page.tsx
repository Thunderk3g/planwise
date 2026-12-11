import Link from "next/link";

import { PageHeader } from "@/components/page";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";

const REPORTS = [
  {
    href: "/reports/status",
    title: "Project status",
    text: "One project: how complete it is phase by phase, what is overdue, open bugs, and the hours people logged in the period.",
  },
  {
    href: "/reports/time",
    title: "Time by person",
    text: "Hours logged in a period by person and by project, and every entry: who worked on which task, for how long, and on what date.",
  },
  {
    href: "/reports/projects",
    title: "All projects",
    text: "Every project you can see on one page: completion, overdue tasks, open bugs and hours.",
  },
];

export default function ReportsPage() {
  return (
    <>
      <PageHeader
        title="Reports"
        description="Choose a period, then print the report or save it as a PDF from the browser's print window. Project admins can also download it as a CSV file."
      />
      <ul className="grid gap-4 md:grid-cols-3">
        {REPORTS.map((report) => (
          <li key={report.href}>
            <Link href={report.href} className="block h-full rounded-lg focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring">
              <Card className="h-full hover:bg-accent">
                <CardHeader>
                  <CardTitle>{report.title}</CardTitle>
                </CardHeader>
                <CardContent className="text-sm text-muted-foreground">{report.text}</CardContent>
              </Card>
            </Link>
          </li>
        ))}
      </ul>
    </>
  );
}
