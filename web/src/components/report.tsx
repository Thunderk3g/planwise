"use client";

/**
 * The frame every report uses. The API returns one structure of named tables; this file draws
 * it on screen and for print, and the CSV download reads the same structure on the server.
 * Figures are labelled either "as of today" (the position now) or "in the period".
 */
import { keepPreviousData, useQuery } from "@tanstack/react-query";
import Link from "next/link";
import { useEffect, type ReactNode } from "react";

import { IssueLink } from "@/components/issue/bits";
import { useUrlFilters } from "@/components/issue/filters";
import { ErrorState, Loading, StatStrip } from "@/components/page";
import { Progress, hours } from "@/components/project/planning";
import { Alert } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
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
  path,
  params = {},
  controls,
  waiting,
  wide = false,
}: {
  title: string;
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

  return (
    <>
      <nav aria-label="Breadcrumb" className="mb-3 text-sm text-muted-foreground print:hidden">
        <Link href="/reports" className="underline">
          Reports
        </Link>{" "}
        / {title}
      </nav>
      <div className="mb-6 flex flex-wrap items-end gap-3 print:hidden">
        {controls}
        <label className="flex flex-col gap-1 text-xs font-medium text-muted-foreground">
          From
          <Input
            type="date"
            className="h-9 text-foreground"
            value={values.start || data?.period.start_date || ""}
            onChange={(event) => set({ start: event.target.value })}
          />
        </label>
        <label className="flex flex-col gap-1 text-xs font-medium text-muted-foreground">
          To
          <Input
            type="date"
            className="h-9 text-foreground"
            value={values.end || data?.period.end_date || ""}
            onChange={(event) => set({ end: event.target.value })}
          />
        </label>
        <div className="flex flex-wrap gap-1">
          {presets(todayIso()).map((preset) => (
            <Button key={preset.label} variant="ghost" size="sm" onClick={() => set({ start: preset.start, end: preset.end })}>
              {preset.label}
            </Button>
          ))}
        </div>
        <div className="ml-auto flex flex-wrap items-center gap-2">
          {ready && data.can_export ? (
            <a
              className="inline-flex h-9 items-center rounded-md bg-muted px-3.5 text-sm font-medium hover:bg-border"
              href={`/api/v1${path}.csv${query}`}
              download
            >
              Download CSV
            </a>
          ) : null}
          <Button disabled={!ready} onClick={() => window.print()} title="Choose “Save as PDF” in the print window to get a PDF file">
            Print or save as PDF
          </Button>
        </div>
      </div>
      {path === null ? (
        <>
          <h1 className="mb-4 text-2xl font-bold tracking-tight">{title}</h1>
          <Alert>{waiting}</Alert>
        </>
      ) : report.error ? (
        <>
          <h1 className="mb-4 text-2xl font-bold tracking-tight">{title}</h1>
          <ErrorState error={report.error} what="this report" />
        </>
      ) : !data ? (
        <>
          <h1 className="mb-4 text-2xl font-bold tracking-tight">{title}</h1>
          <Loading label="Building the report…" />
        </>
      ) : (
        <Sheet report={data} wide={wide} range={range} stale={report.isPlaceholderData} />
      )}
    </>
  );
}

function Sheet({ report, wide, range, stale }: { report: Report; wide: boolean; range: string; stale: boolean }) {
  const span = `${formatDueDate(report.period.start_date)} – ${formatDueDate(report.period.end_date)}`;
  return (
    <article className={cn("report-sheet flex flex-col gap-6", wide && "report-wide", stale && "opacity-60")} aria-busy={stale}>
      <header className="border-b pb-4">
        <h1 className="text-2xl font-bold tracking-tight">{report.title}</h1>
        <p className="mt-1 text-sm text-muted-foreground">{report.scope}</p>
        <dl className="mt-3 flex flex-wrap gap-x-8 gap-y-1 text-sm">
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
        <h2 className="font-semibold text-foreground">How the figures are worked out</h2>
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
        <Link href={`/reports/status?project=${value}${range ? `&${range}` : ""}`} className="font-mono underline">
          {value}
        </Link>
      );
    default:
      return value;
  }
}

function TableView({ table, range }: { table: ReportTable; range: string }) {
  const align = (column: ReportColumn) => (RIGHT.has(column.kind) ? "text-right tabular-nums" : "");
  return (
    <section>
      <div className="flex flex-wrap items-baseline gap-x-3">
        <h2 className="text-lg font-semibold">{table.title}</h2>
        <span className="text-xs text-muted-foreground">{BASIS[table.basis]}</span>
      </div>
      {table.rows.length === 0 ? (
        <p className="mt-2 text-sm text-muted-foreground">{table.empty}</p>
      ) : (
        <div className="mt-2 overflow-x-auto print:overflow-visible">
          <table className="w-full text-left text-sm print:text-xs">
            <thead className="text-muted-foreground">
              <tr>
                {table.columns.map((column) => (
                  <th key={column.key} scope="col" className={cn("whitespace-nowrap py-1 pr-3 font-medium", align(column))}>
                    {column.label}
                  </th>
                ))}
              </tr>
            </thead>
            <tbody>
              {table.rows.map((row, index) => (
                <tr key={index} className="border-t">
                  {table.columns.map((column) => (
                    <td key={column.key} className={cn("py-2 pr-3", align(column), column.kind !== "text" && "whitespace-nowrap")}>
                      <Cell column={column} row={row} range={range} />
                    </td>
                  ))}
                </tr>
              ))}
              {/* The total is an ordinary last row: a table footer would repeat on every printed page. */}
              {table.total ? (
                <tr className="border-t-2 font-semibold">
                  {table.columns.map((column) => (
                    <td key={column.key} className={cn("py-2 pr-3", align(column), column.kind !== "text" && "whitespace-nowrap")}>
                      <Cell column={column.kind === "project" ? { ...column, kind: "text" } : column} row={table.total as ReportRow} range={range} />
                    </td>
                  ))}
                </tr>
              ) : null}
            </tbody>
          </table>
        </div>
      )}
      {table.note ? <p className="mt-2 text-xs text-muted-foreground">{table.note}</p> : null}
    </section>
  );
}
