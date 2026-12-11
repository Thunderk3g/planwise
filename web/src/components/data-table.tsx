"use client";

/**
 * Tables (web/UI.md, "Tables"). Two levels:
 *
 * - DataTable: give it columns and rows; it draws the shadcn Table in a card, sorts on the
 *   columns that say how, hides the columns you mark on narrow screens, and shows a
 *   skeleton while loading and an EmptyState when there is nothing. A column can have a
 *   `footer` (a totals row), and `more` adds "Showing 100 of 240 targets." with "Show more".
 * - SortableHead, RowActions, TableCard and ListMore: the same parts on their own, for a
 *   table that needs something DataTable does not do (sorting on the server, grouped rows)
 *   and for lists that are not tables.
 *   Compose them with Table, TableHeader, TableRow... from "@/components/ui/table".
 */
import { ArrowDownIcon, ArrowUpIcon, ChevronsUpDownIcon, MoreHorizontalIcon } from "lucide-react";
import { useMemo, useState, type ReactNode } from "react";

import { TableSkeleton } from "@/components/page";
import { Button } from "@/components/ui/button";
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuSeparator,
  DropdownMenuTrigger,
} from "@/components/ui/dropdown-menu";
import { Table, TableBody, TableCaption, TableCell, TableFooter, TableHead, TableHeader, TableRow } from "@/components/ui/table";
import { cn } from "@/lib/utils";

export type SortDirection = "asc" | "desc";
export type Sort = { key: string; direction: SortDirection };

const HIDE_BELOW = {
  sm: "hidden sm:table-cell",
  md: "hidden md:table-cell",
  lg: "hidden lg:table-cell",
  xl: "hidden xl:table-cell",
} as const;

export type Column<Row> = {
  /** Unique within the table; also the sort key. */
  key: string;
  /** The column heading: words, or words with something small beside them (a unit, a hint). */
  header: ReactNode;
  cell: (row: Row) => ReactNode;
  /** This column's cell in the totals row at the foot of the table. Give it the rows' sum, or "Total" in the first column. */
  footer?: ReactNode;
  /** Makes the heading a sort button. Return the value to sort by (null sorts last). */
  sortValue?: (row: Row) => string | number | null;
  /** Numbers and dates read best right-aligned. */
  align?: "left" | "right";
  /** Leave this column out below the given width. Keep the first column and the status. */
  hideBelow?: keyof typeof HIDE_BELOW;
  /** The cell that names the row (usually the first): rendered as <th scope="row">. */
  rowHeader?: boolean;
  className?: string;
};

/** The frame around a table: rounded, bordered, and it scrolls sideways inside itself. */
export function TableCard({ children, className }: { children: ReactNode; className?: string }) {
  return (
    <div data-slot="table-card" className={cn("overflow-hidden rounded-lg border bg-card", className)}>
      {children}
    </div>
  );
}

/**
 * A column heading that sorts. Clicking it sorts ascending, then descending. The <th> carries
 * aria-sort, so a screen reader says "sorted ascending".
 */
export function SortableHead({
  children,
  direction,
  onSort,
  align = "left",
  className,
}: {
  children: ReactNode;
  /** How the table is sorted by this column now, or null when it is sorted by another. */
  direction: SortDirection | null;
  onSort: () => void;
  align?: "left" | "right";
  className?: string;
}) {
  const Icon = direction === "asc" ? ArrowUpIcon : direction === "desc" ? ArrowDownIcon : ChevronsUpDownIcon;
  return (
    <TableHead aria-sort={direction === "asc" ? "ascending" : direction === "desc" ? "descending" : "none"} className={cn(align === "right" && "text-right", className)}>
      <button
        type="button"
        onClick={onSort}
        className={cn(
          "-mx-1.5 inline-flex items-center gap-1 rounded-sm px-1.5 py-1 font-medium outline-none hover:bg-accent focus-visible:ring-[3px] focus-visible:ring-ring/50",
          align === "right" && "flex-row-reverse",
        )}
      >
        {children}
        <Icon aria-hidden className={cn("size-3.5", direction ? "text-foreground" : "text-muted-foreground")} />
      </button>
    </TableHead>
  );
}

export type RowAction = {
  label: string;
  onSelect: () => void;
  icon?: ReactNode;
  /** Red, and placed under a line at the end of the menu. Confirm it with useConfirm. */
  destructive?: boolean;
  disabled?: boolean;
};

/**
 * The "⋯" menu at the end of a row, for everything you can do to that row. `label` must name
 * the row ("Actions for Marketing"), because every row has one of these.
 * One action only? Use a plain small Button in the cell instead of a menu.
 */
export function RowActions({ label, actions }: { label: string; actions: RowAction[] }) {
  const safe = actions.filter((action) => !action.destructive);
  const destructive = actions.filter((action) => action.destructive);
  if (!actions.length) return null;
  return (
    <DropdownMenu>
      <DropdownMenuTrigger asChild>
        <Button variant="ghost" size="icon-sm" aria-label={label}>
          <MoreHorizontalIcon aria-hidden />
        </Button>
      </DropdownMenuTrigger>
      <DropdownMenuContent align="end">
        {safe.map((action) => (
          <DropdownMenuItem key={action.label} disabled={action.disabled} onSelect={action.onSelect}>
            {action.icon}
            {action.label}
          </DropdownMenuItem>
        ))}
        {safe.length && destructive.length ? <DropdownMenuSeparator /> : null}
        {destructive.map((action) => (
          <DropdownMenuItem key={action.label} variant="destructive" disabled={action.disabled} onSelect={action.onSelect}>
            {action.icon}
            {action.label}
          </DropdownMenuItem>
        ))}
      </DropdownMenuContent>
    </DropdownMenu>
  );
}

export type More = {
  /** How many are on the page now. */
  shown: number;
  /** How many there are in all, when the server says. Without it only the button is shown. */
  total?: number;
  /** What is counted, in the plural: "tickets", "targets". */
  noun: string;
  /** Asks for the next part. Leave it out when no more can be loaded here; say what to do instead in `note`. */
  onMore?: () => void;
  loading?: boolean;
  /** A sentence after the count: "Choose a shorter period to see the rest." */
  note?: ReactNode;
};

/**
 * The line under a list that is not whole: "Showing 100 of 240 targets." and "Show more".
 * DataTable draws it itself from `more`; use it directly under a list that is not a DataTable.
 * The count is a live region, so a screen reader hears the new count after "Show more".
 */
export function ListMore({ shown, total, noun, onMore, loading = false, note, className }: More & { className?: string }) {
  const counted = total !== undefined && total > shown;
  return (
    <div data-slot="list-more" className={cn("flex flex-wrap items-center justify-between gap-x-4 gap-y-2 text-sm text-muted-foreground", className)}>
      <p role="status" className="min-w-0">
        {counted ? `Showing ${shown.toLocaleString()} of ${total.toLocaleString()} ${noun}.` : `Showing the first ${shown.toLocaleString()} ${noun}.`}
        {note ? <> {note}</> : null}
      </p>
      {onMore ? (
        <Button variant="outline" size="sm" disabled={loading} onClick={onMore}>
          {loading ? "Loading…" : "Show more"}
        </Button>
      ) : null}
    </div>
  );
}

function compare(a: string | number | null, b: string | number | null) {
  if (a === null && b === null) return 0;
  if (a === null) return 1;
  if (b === null) return -1;
  if (typeof a === "number" && typeof b === "number") return a - b;
  return String(a).localeCompare(String(b), undefined, { numeric: true, sensitivity: "base" });
}

export function DataTable<Row>({
  caption,
  columns,
  rows,
  rowKey,
  rowActions,
  initialSort,
  loading = false,
  skeletonRows = 5,
  empty,
  more,
  className,
}: {
  /** What the table lists, for screen readers ("Projects you are a member of"). Not shown. */
  caption: string;
  columns: Column<Row>[];
  rows: Row[] | undefined;
  rowKey: (row: Row) => string;
  /** The menu at the end of each row; return [] for a row with nothing to do. */
  rowActions?: (row: Row) => { label: string; actions: RowAction[] };
  initialSort?: Sort;
  loading?: boolean;
  skeletonRows?: number;
  /** Shown instead of the table when there are no rows: an <EmptyState>. */
  empty?: ReactNode;
  /** When the rows are only the first part of the list: the count and "Show more", at the foot of the card. */
  more?: More | null;
  className?: string;
}) {
  const [sort, setSort] = useState<Sort | null>(initialSort ?? null);
  const sorted = useMemo(() => {
    const list = rows ?? [];
    const column = sort ? columns.find((c) => c.key === sort.key) : undefined;
    if (!sort || !column?.sortValue) return list;
    const value = column.sortValue;
    const order = [...list].sort((a, b) => compare(value(a), value(b)));
    return sort.direction === "desc" ? order.reverse() : order;
  }, [rows, sort, columns]);

  if (loading) return <TableSkeleton rows={skeletonRows} columns={Math.min(columns.length, 5)} className={className} />;
  if (!sorted.length && empty) return <>{empty}</>;

  return (
    <TableCard className={className}>
      <Table>
        <TableCaption className="sr-only">{caption}</TableCaption>
        <TableHeader className="bg-muted/50">
          <TableRow className="hover:bg-transparent">
            {columns.map((column) => {
              const classes = cn("px-3", column.hideBelow && HIDE_BELOW[column.hideBelow], column.className);
              if (!column.sortValue) {
                return (
                  <TableHead key={column.key} className={cn(classes, column.align === "right" && "text-right")}>
                    {column.header}
                  </TableHead>
                );
              }
              const direction = sort?.key === column.key ? sort.direction : null;
              return (
                <SortableHead
                  key={column.key}
                  direction={direction}
                  align={column.align}
                  className={classes}
                  onSort={() => setSort({ key: column.key, direction: direction === "asc" ? "desc" : "asc" })}
                >
                  {column.header}
                </SortableHead>
              );
            })}
            {rowActions ? (
              <TableHead className="w-10 px-3">
                <span className="sr-only">Actions</span>
              </TableHead>
            ) : null}
          </TableRow>
        </TableHeader>
        <TableBody>
          {sorted.map((row) => {
            const menu = rowActions?.(row);
            return (
              <TableRow key={rowKey(row)}>
                {columns.map((column) => {
                  const classes = cn(
                    "px-3 py-2.5",
                    column.align === "right" && "text-right tabular-nums",
                    column.hideBelow && HIDE_BELOW[column.hideBelow],
                    column.className,
                  );
                  return column.rowHeader ? (
                    <th key={column.key} scope="row" className={cn("text-left align-middle font-normal whitespace-normal", classes)}>
                      {column.cell(row)}
                    </th>
                  ) : (
                    <TableCell key={column.key} className={classes}>
                      {column.cell(row)}
                    </TableCell>
                  );
                })}
                {rowActions ? (
                  <TableCell className="px-3 py-1 text-right">{menu ? <RowActions label={menu.label} actions={menu.actions} /> : null}</TableCell>
                ) : null}
              </TableRow>
            );
          })}
        </TableBody>
        {columns.some((column) => column.footer !== undefined) ? (
          <TableFooter>
            <TableRow className="hover:bg-transparent">
              {columns.map((column, index) => {
                const classes = cn(
                  "px-3 py-2.5",
                  column.align === "right" && "text-right tabular-nums",
                  column.hideBelow && HIDE_BELOW[column.hideBelow],
                  column.className,
                );
                return index === 0 ? (
                  <th key={column.key} scope="row" className={cn("text-left align-middle", classes)}>
                    {column.footer}
                  </th>
                ) : (
                  <TableCell key={column.key} className={classes}>
                    {column.footer}
                  </TableCell>
                );
              })}
              {rowActions ? <TableCell /> : null}
            </TableRow>
          </TableFooter>
        ) : null}
      </Table>
      {more ? <ListMore {...more} className="border-t px-3 py-2" /> : null}
    </TableCard>
  );
}
