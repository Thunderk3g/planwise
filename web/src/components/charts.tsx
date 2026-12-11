"use client";

/**
 * Small charts for the dashboards, drawn with plain elements so they follow the theme.
 * Columns grow from one baseline with 4px rounded tops; touching parts are split by a 2px
 * gap; each chart has a legend when it shows more than one series and values in a tooltip
 * on hover or focus. Colours are the theme's chart tokens (--chart-1 to --chart-5 in
 * globals.css), checked for colour-blind separation in light and dark.
 *
 * Without sight: a ColumnChart is a group named by `label`; each column group is a button
 * whose name says its label and every value ("12 Oct: Created 3, Finished 2"), so the
 * figures can be read one by one or reached with Tab. A StackedBars row is an image whose
 * name lists its parts.
 */
import Link from "next/link";
import { useState } from "react";

import { cn } from "@/lib/utils";

export type Series = { key: string; label: string; color: string };
type Tip = { x: number; y: number; title: string; lines: string[] } | null;

const weekLabel = new Intl.DateTimeFormat("en-GB", { day: "numeric", month: "short", timeZone: "UTC" });

export function formatWeek(day: string) {
  return weekLabel.format(new Date(`${day}T00:00:00Z`));
}

export function Legend({ series, className }: { series: Series[]; className?: string }) {
  return (
    <ul className={cn("flex flex-wrap items-center gap-x-4 gap-y-1 text-xs text-muted-foreground", className)}>
      {series.map((s) => (
        <li key={s.key} className="flex items-center gap-1.5">
          <span aria-hidden className="size-2.5 shrink-0 rounded-[3px]" style={{ background: s.color }} />
          {s.label}
        </li>
      ))}
    </ul>
  );
}

function Tooltip({ tip }: { tip: Tip }) {
  if (!tip) return null;
  return (
    <div
      role="presentation"
      className="pointer-events-none absolute z-10 min-w-32 -translate-x-1/2 -translate-y-full rounded-md border bg-popover px-2.5 py-1.5 text-xs text-popover-foreground shadow-md"
      style={{ left: tip.x, top: tip.y - 6 }}
    >
      <div className="font-semibold">{tip.title}</div>
      {tip.lines.map((line) => (
        <div key={line} className="tabular-nums text-muted-foreground">
          {line}
        </div>
      ))}
    </div>
  );
}

function niceMax(value: number) {
  if (value <= 4) return 4;
  const step = 10 ** Math.floor(Math.log10(value));
  for (const m of [1, 2, 2.5, 5, 10]) if (m * step >= value) return m * step;
  return 10 * step;
}

/**
 * Columns, one group per week (or any label), one column per series. The whole group is the
 * hover target, and the tooltip lists every series for it.
 */
export function ColumnChart({
  data,
  series,
  label,
  format = (n) => String(n),
  height = 160,
}: {
  data: { label: string; values: Record<string, number> }[];
  series: Series[];
  label: string;
  format?: (n: number) => string;
  height?: number;
}) {
  const [tip, setTip] = useState<Tip>(null);
  const max = niceMax(Math.max(0, ...data.flatMap((d) => series.map((s) => d.values[s.key] ?? 0))));
  const ticks = [max, max / 2, 0];
  const show = (target: HTMLElement, d: (typeof data)[number]) => {
    const box = target.getBoundingClientRect();
    const frame = target.closest("[data-chart]")!.getBoundingClientRect();
    const top = Math.max(0, ...series.map((s) => d.values[s.key] ?? 0)) / max;
    setTip({
      x: Math.min(Math.max(box.left - frame.left + box.width / 2, 64), frame.width - 64),
      y: box.top - frame.top + box.height * (1 - top),
      title: d.label,
      lines: series.map((s) => `${s.label}: ${format(d.values[s.key] ?? 0)}`),
    });
  };
  return (
    <div className="@container flex flex-col gap-2">
      {series.length > 1 ? <Legend series={series} /> : null}
      <div className="relative" data-chart onMouseLeave={() => setTip(null)}>
        {/* A group, not an image: the columns inside are buttons, and an image hides what is inside it. */}
        <div role="group" aria-label={label} className="grid grid-cols-[2.25rem_minmax(0,1fr)] gap-x-1.5">
          <div className="relative text-right text-[11px] tabular-nums text-muted-foreground" style={{ height }} aria-hidden>
            {ticks.map((t, i) => (
              <span key={i} className="absolute right-0 -translate-y-1/2" style={{ top: `${(i / 2) * 100}%` }}>
                {format(t)}
              </span>
            ))}
          </div>
          <div className="relative" style={{ height }}>
            {ticks.map((_, i) => (
              <div key={i} aria-hidden className={cn("absolute inset-x-0 border-t", i === 2 ? "border-border" : "border-dashed border-border/70")} style={{ top: `${(i / 2) * 100}%` }} />
            ))}
            <div className="absolute inset-0 flex items-end">
              {data.map((d) => (
                <button
                  key={d.label}
                  type="button"
                  className="group flex h-full flex-1 items-end justify-center gap-0.5 rounded-sm outline-none hover:bg-muted/60 focus-visible:bg-muted/60 focus-visible:ring-[3px] focus-visible:ring-ring/50"
                  aria-label={`${d.label}: ${series.map((s) => `${s.label} ${format(d.values[s.key] ?? 0)}`).join(", ")}`}
                  onMouseEnter={(e) => show(e.currentTarget, d)}
                  onFocus={(e) => show(e.currentTarget, d)}
                  onBlur={() => setTip(null)}
                >
                  {series.map((s) => {
                    const value = d.values[s.key] ?? 0;
                    return (
                      <span
                        key={s.key}
                        aria-hidden
                        className="w-full max-w-4 rounded-t-[4px]"
                        style={{ height: value ? `max(2px, ${(value / max) * 100}%)` : 0, background: s.color }}
                      />
                    );
                  })}
                </button>
              ))}
            </div>
          </div>
          <span aria-hidden />
          <div className="mt-1 flex text-[11px] text-muted-foreground" aria-hidden>
            {data.map((d, i) => (
              <span key={d.label} className={cn("flex-1 whitespace-nowrap text-center", i % 2 === 1 && data.length > 7 && "@max-md:invisible")}>
                {d.label}
              </span>
            ))}
          </div>
        </div>
        <Tooltip tip={tip} />
      </div>
    </div>
  );
}

/**
 * One horizontal bar per row, split into parts (for example to do, in progress, done), the
 * total at the end. Hovering a part shows its value and share.
 */
export function StackedBars({
  rows,
  parts,
  label,
}: {
  rows: { label: string; href?: string; values: Record<string, number>; note?: React.ReactNode }[];
  parts: Series[];
  label: string;
}) {
  const [tip, setTip] = useState<Tip>(null);
  const max = Math.max(1, ...rows.map((r) => parts.reduce((sum, p) => sum + (r.values[p.key] ?? 0), 0)));
  return (
    <div className="flex flex-col gap-3">
      <Legend series={parts} />
      <div className="relative" data-chart onMouseLeave={() => setTip(null)}>
        <ul aria-label={label} className="flex flex-col gap-2.5">
          {rows.map((row) => {
            const total = parts.reduce((sum, p) => sum + (row.values[p.key] ?? 0), 0);
            return (
              <li key={row.label} className="grid grid-cols-[1fr_auto] items-center gap-x-3 gap-y-1 text-sm sm:grid-cols-[minmax(6rem,10rem)_1fr_auto]">
                {row.href ? (
                  <Link href={row.href} className="truncate rounded-sm font-medium outline-none hover:underline focus-visible:ring-[3px] focus-visible:ring-ring/50" title={row.label}>
                    {row.label}
                  </Link>
                ) : (
                  <span className="truncate font-medium">{row.label}</span>
                )}
                <div
                  className="flex h-3.5 gap-0.5 max-sm:col-span-2 max-sm:row-start-2"
                  style={{ width: `${Math.max(total ? 2 : 0, (total / max) * 100)}%` }}
                  role="img"
                  aria-label={`${row.label}: ${parts.map((p) => `${row.values[p.key] ?? 0} ${p.label.toLowerCase()}`).join(", ")}`}
                >
                  {parts.map((p) => {
                    const value = row.values[p.key] ?? 0;
                    if (!value) return null;
                    return (
                      <span
                        key={p.key}
                        className="h-full first:rounded-l-[4px] last:rounded-r-[4px]"
                        style={{ flexGrow: value, flexBasis: 0, background: p.color }}
                        onMouseEnter={(e) => {
                          const box = e.currentTarget.getBoundingClientRect();
                          const parent = e.currentTarget.closest("[data-chart]")!.getBoundingClientRect();
                          setTip({
                            x: Math.min(Math.max(box.left - parent.left + box.width / 2, 64), parent.width - 64),
                            y: box.top - parent.top,
                            title: `${row.label} · ${p.label}`,
                            lines: [`${value} of ${total} (${Math.round((value / total) * 100)}%)`],
                          });
                        }}
                      />
                    );
                  })}
                </div>
                <span className="flex items-center gap-2 whitespace-nowrap text-xs tabular-nums text-muted-foreground">
                  {total}
                  {row.note}
                </span>
              </li>
            );
          })}
        </ul>
        <Tooltip tip={tip} />
      </div>
    </div>
  );
}

// Series colours are the theme's chart tokens, one meaning each wherever a chart is drawn:
// --chart-1 (blue) = in progress or created, --chart-2 (green) = done, finished or hours,
// --chart-3 (grey) = not started.
export const STATUS_PARTS: Series[] = [
  { key: "todo", label: "To do", color: "var(--chart-3)" },
  { key: "in_progress", label: "In progress", color: "var(--chart-1)" },
  { key: "done", label: "Done", color: "var(--chart-2)" },
];

export const FLOW_SERIES: Series[] = [
  { key: "created", label: "Created", color: "var(--chart-1)" },
  { key: "finished", label: "Finished", color: "var(--chart-2)" },
];

export const HOURS_SERIES: Series[] = [{ key: "hours", label: "Hours", color: "var(--chart-2)" }];
