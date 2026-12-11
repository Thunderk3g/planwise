"use client";

/**
 * The frame every report uses. The API returns one structure of named tables; this file draws
 * it on screen and for print, and the CSV download reads the same structure on the server.
 * Figures are labelled either "as of today" (the position now) or "in the period".
 */
import { keepPreviousData, useQuery } from "@tanstack/react-query";
import { DownloadIcon, FileBarChartIcon, PrinterIcon } from "lucide-react";
import Link from "next/link";
import { useEffect, type ReactNode } from "react";

import { TableCard } from "@/components/data-table";
import { FilterBar } from "@/components/filter-bar";
import { Field } from "@/components/form";
import { IssueLink } from "@/components/issue/bits";
import { useUrlFilters } from "@/components/issue/filters";
import { EmptyState, ErrorState, PageHeader, StatStrip, TableSkeleton } from "@/components/page";
import { Progress, hours } from "@/components/project/planning";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Skeleton } from "@/components/ui/skeleton";
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table";
import { apiGet } from "@/lib/api";
import { addDays, formatDueDate, todayIso } from "@/lib/format";
import type { Report, ReportColumn, ReportFigure, ReportRow, ReportTable } from "@/lib/types";
import { cn } from "@/lib/utils";

const BASIS = { position: "As of today", activity: "In the period" };
const RIGHT = new Set(["number", "hours"]);

function presets(today: string) {
  const monthStart = `${today.slice(0, 8)}01`;
  const lastMonthEnd = addDays(monthStart, -1);
  return [
    { label: "Last 7 days", start: addDays(today, -6), end: today },
    { label: "Last 30 days", start: null, end: null }, // the default
    { label: "This month", start: monthStart, end: today },
    { label: "Last month", start: `${lastMonthEnd.slice(0, 8)}01`, end: lastMonthEnd },
  ];
}

function generatedAt(report: Report): string {
  const format = new Intl.DateTimeFormat("en-GB", {
    day: "numeric",
    month: "short",
    year: "numeric",
    hour: "2-digit",
    minute: "2-digit",
    timeZone: report.timezone,
  });
  return `${format.format(new Date(report.generated_at))} (${report.timezone})`;
}

export function ReportFrame({
  title,
  description,
  path,
  params = {},
  controls,
  waiting,
  wide = false,
}: {
  title: string;
  /** One line under the title that says what the report shows. */
  description?: string;
  /** API path without the query string; null while something must be chosen first. */
  path: string | null;
  params?: Record<string, string>;
  controls?: ReactNode;
  /** Shown while `path` is null. */
  waiting?: string;
  /** Print on a landscape page (for tables with many columns). */
  wide?: boolean;
}) {
  const { values, set } = useUrlFilters(["start", "end"]);
  const search = new URLSearchParams();
  if (values.start) search.set("start_date", values.start);
  if (values.end) search.set("end_date", values.end);
  for (const [key, value] of Object.entries(params)) if (value) search.set(key, value);
  const query = search.size ? `?${search}` : "";

  const report = useQuery({
    queryKey: ["report", path, query],
    queryFn: () => apiGet<Report>(`${path}${query}`),
    enabled: path !== null,
    placeholderData: keepPreviousData,
  });
  const data = path === null ? undefined : report.data;
  const ready = !!data && !report.isFetching && !report.error;

  // The browser offers the page title as the PDF file name.
  useEffect(() => {
    if (!data) return;
    const before = document.title;
    document.title = `Planwise ${data.title} ${data.period.start_date} to ${data.period.end_date}`;
    return () => {
      document.title = before;
    };
  }, [data]);

  const range = [values.start && `start=${values.start}`, values.end && `end=${values.end}`]
    .filter(Boolean)
    .join("&");

  const chosen = (preset: { start: string | null; end: string | null }) =>
    (values.start || null) === preset.start && (values.end || null) === preset.end;

  return (
    <>
      <PageHeader
        className="print:hidden"
        breadcrumbs={[{ label: "Reports", href: "/reports" }, { label: title }]}
        title={title}
        description={description}
        actions={
          <>
            {ready && data.can_export ? (
              <Button asChild variant="outline">
                <a href={`/api/v1${path}.csv${query}`} download>
                  <DownloadIcon aria-hidden />
                  Download CSV
                </a>
              </Button>
            ) : null}
            <Button disabled={!ready} onClick={() => window.print()} title="Choose “Save as PDF” in the print window to get a PDF file">
              <PrinterIcon aria-hidden />
              Print or save as PDF
            </Button>
          </>
        }
      />
      <FilterBar label="Choose what the report covers" className="items-end rounded-lg border bg-card px-3 py-3 print:hidden">
        {controls}
        <Field compact label="From" className="min-w-36 flex-1 sm:flex-none">
          {(props) => (
            <Input
              {...props}
              type="date"
              value={values.start || data?.period.start_date || ""}
              onChange={(event) => set({ start: event.target.value })}
            />
          )}
        </Field>
        <Field compact label="To" className="min-w-36 flex-1 sm:flex-none">
          {(props) => (
            <Input
              {...props}
              type="date"
              value={values.end || data?.period.end_date || ""}
              onChange={(event) => set({ end: event.target.value })}
            />
          )}
        </Field>
        <div role="group" aria-label="Quick periods" className="flex flex-wrap gap-1">
          {presets(todayIso()).map((preset) => (
            <Button
              key={preset.label}
              variant={chosen(preset) ? "secondary" : "ghost"}
              aria-pressed={chosen(preset)}
              onClick={() => set({ start: preset.start, end: preset.end })}
            >
              {preset.label}
            </Button>
          ))}
        </div>
      </FilterBar>
      {path === null ? (
        <EmptyState icon={<FileBarChartIcon />} title="Choose a project">
          {waiting}
        </EmptyState>
      ) : report.error ? (
        <ErrorState error={report.error} what="this report" onRetry={() => void report.refetch()} />
      ) : !data ? (
        <div role="status" aria-busy="true" className="flex flex-col gap-4">
          <span className="sr-only">Building the report…</span>
          <Skeleton className="h-5 w-72 max-w-full" />
          <Skeleton className="h-[4.75rem] w-full rounded-lg" />
          <TableSkeleton rows={6} columns={5} />
        </div>
      ) : (
        <Sheet report={data} wide={wide} range={range} stale={report.isPlaceholderData} />
      )}
    </>
  );
}

function Sheet({ report, wide, range, stale }: { report: Report; wide: boolean; range: string; stale: boolean }) {
  const span = `${formatDueDate(report.period.start_date)} – ${formatDueDate(report.period.end_date)}`;
  return (
    <article className={cn("report-sheet flex min-w-0 flex-col gap-6", wide && "report-wide", stale && "opacity-60")} aria-busy={stale}>
      <header className="border-b pb-4">
        {/* On screen the page header carries the title; this one is for paper and PDF. */}
        <h1 className="mb-1 hidden text-2xl leading-tight font-bold tracking-tight print:block">{report.title}</h1>
        <p className="text-sm text-muted-foreground">{report.scope}</p>
        <dl className="mt-2 flex flex-wrap gap-x-8 gap-y-1 text-sm">
          <div>
            <dt className="inline text-muted-foreground">Period: </dt>
            <dd className="inline font-medium">{span}</dd>
          </div>
          <div>
            <dt className="inline text-muted-foreground">Generated: </dt>
            <dd className="inline font-medium">
              {generatedAt(report)} by {report.generated_by}
            </dd>
          </div>
        </dl>
      </header>
      <Figures
        title={BASIS.position}
        hint="The position when this report was made. Changing the period does not change these."
        figures={report.summary.filter((figure) => figure.basis === "position")}
      />
      <Figures
        title={BASIS.activity}
        hint={span}
        figures={report.summary.filter((figure) => figure.basis === "activity")}
      />
      {report.tables.map((table) => (
        <TableView key={table.id} table={table} range={range} />
      ))}
      <section className="report-block border-t pt-4 text-sm text-muted-foreground">
        <h2 className="text-base font-semibold text-foreground">How the figures are worked out</h2>
        <ul className="mt-2 list-disc space-y-1 pl-5">
          {report.definitions.map((line) => (
            <li key={line}>{line}</li>
          ))}
        </ul>
      </section>
    </article>
  );
}

function figureValue(figure: ReportFigure): string {
  if (figure.kind === "percent") return `${figure.value}%`;
  if (figure.kind === "hours") return hours(figure.value);
  return String(figure.value);
}

function Figures({ title, hint, figures }: { title: string; hint: string; figures: ReportFigure[] }) {
  if (!figures.length) return null;
  return (
    <section className="report-block">
      <h2 className="text-sm font-semibold">
        {title} <span className="font-normal text-muted-foreground">· {hint}</span>
      </h2>
      <StatStrip className="mt-2" stats={figures.map((figure) => ({ label: figure.label, value: figureValue(figure), detail: figure.detail || undefined }))} />
    </section>
  );
}

function Cell({ column, row, range }: { column: ReportColumn; row: ReportRow; range: string }) {
  const value = row[column.key];
  if (value === undefined || value === "") return null;
  if (value === null) return column.kind === "date" ? "–" : null;
  switch (column.kind) {
    case "hours":
      return hours(Number(value));
    case "percent":
      return <Progress percent={Number(value)} />;
    case "date":
      return formatDueDate(String(value));
    case "time":
      return <span className="whitespace-nowrap tabular-nums">{value}</span>;
    case "issue":
      return <IssueLink issueKey={String(value)} className="font-mono text-muted-foreground" />;
    case "project":
      return (
        <Link href={`/reports/status?project=${value}${range ? `&${range}` : ""}`} className="font-mono text-primary underline underline-offset-2 print:text-foreground">
          {value}
        </Link>
      );
    default:
      return value;
  }
}

function TableView({ table, range }: { table: ReportTable; range: string }) {
  const cell = (column: ReportColumn) =>
    cn("px-3 py-2 print:px-1.5 print:py-1", RIGHT.has(column.kind) && "text-right tabular-nums", column.kind === "text" && "min-w-36 whitespace-normal print:min-w-0");
  return (
    <section className="flex min-w-0 flex-col gap-2">
      <div className="flex flex-wrap items-baseline gap-x-3">
        <h2 className="text-lg leading-tight font-semibold">{table.title}</h2>
        <span className="text-xs text-muted-foreground">{BASIS[table.basis]}</span>
      </div>
      {table.rows.length === 0 ? (
        <p className="rounded-lg border bg-card px-3 py-3 text-sm text-muted-foreground print:border-0 print:p-0">{table.empty}</p>
      ) : (
        // On paper the table is not a card and must not clip: the browser splits it over pages.
        <TableCard className="print:overflow-visible print:rounded-none print:border-0 print:[&_[data-slot=table-container]]:overflow-visible">
          <Table className="print:text-xs">
            <TableHeader className="bg-muted/50 print:bg-transparent">
              <TableRow className="hover:bg-transparent">
                {table.columns.map((column) => (
                  <TableHead key={column.key} scope="col" className={cn("px-3 text-muted-foreground print:h-auto print:px-1.5 print:py-1", RIGHT.has(column.kind) && "text-right")}>
                    {column.label}
                  </TableHead>
                ))}
              </TableRow>
            </TableHeader>
            <TableBody>
              {table.rows.map((row, index) => (
                <TableRow key={index}>
                  {table.columns.map((column) => (
                    <TableCell key={column.key} className={cell(column)}>
                      <Cell column={column} row={row} range={range} />
                    </TableCell>
                  ))}
                </TableRow>
              ))}
              {/* The total is an ordinary last row: a table footer would repeat on every printed page. */}
              {table.total ? (
                <TableRow className="border-t-2 bg-muted/30 font-semibold hover:bg-muted/30 print:bg-transparent">
                  {table.columns.map((column) => (
                    <TableCell key={column.key} className={cell(column)}>
                      <Cell column={column.kind === "project" ? { ...column, kind: "text" } : column} row={table.total as ReportRow} range={range} />
                    </TableCell>
                  ))}
                </TableRow>
              ) : null}
            </TableBody>
          </Table>
        </TableCard>
      )}
      {table.note ? <p className="text-xs text-muted-foreground">{table.note}</p> : null}
    </section>
  );
}
