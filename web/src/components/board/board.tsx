"use client";

/**
 * Kanban board (architecture.md 8, M16, M22).
 * - Drag cards within and between columns from anywhere on the card (mouse, touch after a
 *   short press, or keyboard). A plain click or tap opens the card.
 * - Every card also has a "Move to…" menu.
 * - Phones show one column at a time with a status switcher.
 * - Polls every 20 seconds while visible; an unchanged board costs a 304.
 */
import {
  DndContext,
  DragOverlay,
  KeyboardSensor,
  PointerSensor,
  TouchSensor,
  closestCorners,
  useDroppable,
  useSensor,
  useSensors,
  type DragEndEvent,
  type DragOverEvent,
  type DragStartEvent,
} from "@dnd-kit/core";
import { SortableContext, arrayMove, sortableKeyboardCoordinates, useSortable, verticalListSortingStrategy } from "@dnd-kit/sortable";
import { CSS } from "@dnd-kit/utilities";
import { keepPreviousData, useMutation, useQuery, useQueryClient } from "@tanstack/react-query";

import { refreshProgress } from "@/lib/progress";
import Link from "next/link";
import { useRouter } from "next/navigation";
import { useEffect, useMemo, useRef, useState, useSyncExternalStore } from "react";

import { ChoiceSelect } from "@/components/commit-inputs";
import { Avatar, DueDate, LabelChip, PriorityIcon, RepeatLine, TypeIcon } from "@/components/issue/bits";
import { EmptyState, ErrorState, Loading } from "@/components/page";
import { useProject } from "@/components/project/context";
import { Alert } from "@/components/ui/alert";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Select } from "@/components/ui/input";
import { ApiError, apiPost, errorText, request, toApiError } from "@/lib/api";
import { formatDueDate } from "@/lib/format";
import { pollEvery } from "@/lib/polling";
import type { Issue, IssueDetail, StatusRef } from "@/lib/types";
import { cn } from "@/lib/utils";

type Column = StatusRef & { position: number; issue_ids: string[]; total: number };
type BoardData = {
  columns: Column[];
  issues: Issue[];
  sprint: { id: string; name: string; end_date: string | null } | null;
  done_window_days: number;
};
type Items = Record<string, string[]>;

const POLL_MS = 20_000;
const PAGE = 200;

function useWide() {
  return useSyncExternalStore(
    (notify) => {
      const query = window.matchMedia("(min-width: 768px)");
      query.addEventListener("change", notify);
      return () => query.removeEventListener("change", notify);
    },
    () => window.matchMedia("(min-width: 768px)").matches,
    () => true,
  );
}

function itemsOf(data: BoardData): Items {
  return Object.fromEntries(data.columns.map((c) => [c.id, [...c.issue_ids]]));
}

export function Board() {
  const { project, canWrite } = useProject();
  const queryClient = useQueryClient();
  const wide = useWide();
  const [limit, setLimit] = useState(PAGE);
  const [showAll, setShowAll] = useState(false);
  // One ETag per address asked for (limit and sprint choice are part of it): an ETag from
  // one view must never be sent for another, or the server answers "unchanged" for a view
  // this tab has never loaded.
  const etags = useRef(new Map<string, string>());
  const queryKey = useMemo(() => ["board", project.key, limit, showAll] as const, [project.key, limit, showAll]);

  const board = useQuery({
    queryKey,
    queryFn: async () => {
      const path = `/projects/${project.key}/board?column_limit=${limit}&sprint=${showAll ? "all" : "active"}`;
      // "If unchanged, send nothing" only makes sense when this view is already loaded.
      const previous = queryClient.getQueryData<BoardData>(queryKey);
      const known = previous ? etags.current.get(path) : undefined;
      let response = await request<Response>("GET", path, { rawResponse: true, headers: known ? { "If-None-Match": known } : {} });
      if (response.status === 304) {
        if (previous) return previous;
        // Nothing to fall back on: ask again for the whole board.
        response = await request<Response>("GET", path, { rawResponse: true });
      }
      if (!response.ok) throw await toApiError(response);
      const tag = response.headers.get("etag");
      if (tag) etags.current.set(path, tag);
      else etags.current.delete(path);
      return (await response.json()) as BoardData;
    },
    // "Load more" and the sprint switch ask for a different view: keep showing the cards
    // already loaded until the new ones arrive, instead of the full "Loading" screen.
    placeholderData: keepPreviousData,
    // Always ask the server when the board opens (an unchanged board costs a 304), so a
    // status changed on an item's page shows at once instead of after the next poll.
    staleTime: 0,
    refetchOnMount: "always",
    refetchInterval: pollEvery(POLL_MS),
    refetchIntervalInBackground: false,
    refetchOnWindowFocus: true,
  });

  const [items, setItems] = useState<Items>({});
  const [activeId, setActiveId] = useState<string | null>(null);
  const dragStart = useRef<{ container: string; index: number } | null>(null);
  // The click that ends a drag must not open the card.
  const lastDragEnd = useRef(0);
  const justDragged = () => Date.now() - lastDragEnd.current < 300;
  const [error, setError] = useState<string | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const [selectedColumn, setSelectedColumn] = useState<string | null>(null);

  const issues = useMemo(() => new Map((board.data?.issues ?? []).map((i) => [i.id, i])), [board.data]);

  const move = useMutation({
    mutationFn: (args: { issue: Issue; statusId: string; afterId: string | null; beforeId: string | null }) =>
      apiPost<IssueDetail>(`/issues/${args.issue.key}/move`, {
        status_id: args.statusId,
        after_id: args.afterId,
        before_id: args.beforeId,
      }),
    onMutate: () => {
      setError(null);
      setNotice(null);
    },
    onSuccess: (data) => {
      const next = data.next_occurrence;
      if (next) {
        const due = next.due_date ? `, due ${formatDueDate(next.due_date)}` : "";
        setNotice(`${data.key} is done. It repeats, so its next copy ${next.key} was added to ${next.status}${due}.`);
      }
    },
    onError: (err) => {
      setError(errorText(err));
      if (board.data) setItems(itemsOf(board.data));
    },
    onSettled: () => {
      etags.current.clear();
      void queryClient.invalidateQueries({ queryKey: ["board", project.key] });
      void queryClient.invalidateQueries({ queryKey: ["issues"] });
      refreshProgress(queryClient, project.key);
    },
  });

  // Take the server's order whenever it changes, except in the middle of a drag and while a
  // move is being saved: a poll that lands in between still has the old order and would
  // snap the card back for a moment.
  const saving = move.isPending;
  useEffect(() => {
    if (board.data && !activeId && !saving) {
      // eslint-disable-next-line react-hooks/set-state-in-effect
      setItems(itemsOf(board.data));
    }
  }, [board.data, activeId, saving]);

  const sensors = useSensors(
    useSensor(PointerSensor, { activationConstraint: { distance: 6 } }),
    useSensor(TouchSensor, { activationConstraint: { delay: 250, tolerance: 6 } }),
    useSensor(KeyboardSensor, { coordinateGetter: sortableKeyboardCoordinates }),
  );

  if (board.isPending) return <Loading label="Loading the board…" />;
  // A failed refresh must not take a loaded board away: keep the cards and say so.
  const loaded = board.data;
  if (!loaded) {
    return (
      <div className="flex flex-col gap-3">
        <ErrorState error={board.error} />
        {!(board.error instanceof ApiError && board.error.status === 401) ? (
          <Button variant="outline" className="self-start" onClick={() => void board.refetch()}>
            Try again
          </Button>
        ) : null}
      </div>
    );
  }
  const data: BoardData = loaded;
  const columns = data.columns;
  const container = (id: string) => (id in items ? id : Object.keys(items).find((key) => items[key].includes(id)));

  function onDragStart(event: DragStartEvent) {
    const id = String(event.active.id);
    const from = container(id);
    if (!from) return;
    setActiveId(id);
    dragStart.current = { container: from, index: items[from].indexOf(id) };
  }

  function onDragOver(event: DragOverEvent) {
    const { active, over } = event;
    if (!over) return;
    const from = container(String(active.id));
    const to = container(String(over.id));
    if (!from || !to || from === to) return;
    setItems((prev) => {
      const target = prev[to];
      const overIndex = target.indexOf(String(over.id));
      const index = over.id in prev ? target.length : overIndex >= 0 ? overIndex : target.length;
      return {
        ...prev,
        [from]: prev[from].filter((i) => i !== active.id),
        [to]: [...target.slice(0, index), String(active.id), ...target.slice(index)],
      };
    });
  }

  function finish(id: string, to: string, list: string[]) {
    const start = dragStart.current;
    dragStart.current = null;
    lastDragEnd.current = Date.now();
    setActiveId(null);
    const index = list.indexOf(id);
    if (start && start.container === to && start.index === index) return;
    const issue = issues.get(id);
    if (!issue) return;
    move.mutate({ issue, statusId: to, afterId: list[index - 1] ?? null, beforeId: list[index + 1] ?? null });
  }

  function onDragEnd(event: DragEndEvent) {
    const { active, over } = event;
    const id = String(active.id);
    const to = over ? container(String(over.id)) : undefined;
    if (!to) {
      lastDragEnd.current = Date.now();
      setActiveId(null);
      setItems(itemsOf(data));
      return;
    }
    let list = items[to];
    if (over && !(over.id in items)) {
      const oldIndex = list.indexOf(id);
      const newIndex = list.indexOf(String(over.id));
      if (oldIndex !== newIndex && oldIndex >= 0 && newIndex >= 0) list = arrayMove(list, oldIndex, newIndex);
    }
    setItems((prev) => ({ ...prev, [to]: list }));
    finish(id, to, list);
  }

  function moveTo(issue: Issue, statusId: string) {
    const target = (items[statusId] ?? []).filter((i) => i !== issue.id);
    setItems((prev) => {
      const next: Items = {};
      for (const [key, ids] of Object.entries(prev)) next[key] = ids.filter((i) => i !== issue.id);
      next[statusId] = [...target, issue.id];
      return next;
    });
    move.mutate({ issue, statusId, afterId: target[target.length - 1] ?? null, beforeId: null });
  }

  const totalCards = columns.reduce((n, c) => n + c.total, 0);
  const visibleColumns = wide ? columns : columns.filter((c) => c.id === (selectedColumn ?? columns[0]?.id));
  const activeIssue = activeId ? issues.get(activeId) : undefined;

  return (
    <div className="flex flex-col gap-3">
      <div className="flex flex-wrap items-center gap-3 text-sm">
        {data.sprint ? (
          <span>
            <Badge tone="in_progress">Sprint</Badge> <strong>{data.sprint.name}</strong>
            {data.sprint.end_date ? ` · ends ${formatDueDate(data.sprint.end_date)}` : ""}
          </span>
        ) : null}
        {project.sprints_enabled ? (
          <label className="flex items-center gap-2">
            <input type="checkbox" checked={showAll} onChange={(e) => setShowAll(e.target.checked)} />
            Show items outside the active sprint
          </label>
        ) : null}
        <span className="text-muted-foreground">Done items stay for {data.done_window_days} days.</span>
        {move.isPending ? <span role="status">Saving…</span> : null}
      </div>
      {board.error ? (
        <Alert tone="warn">
          Can&apos;t refresh the board right now. Planwise keeps trying; what you see may be out of date.
        </Alert>
      ) : null}
      {error ? <Alert tone="danger">{error}</Alert> : null}
      {notice ? (
        <Alert tone="info" className="flex items-start justify-between gap-3">
          <span>{notice}</span>
          <button type="button" className="text-muted-foreground hover:text-foreground" aria-label="Dismiss" onClick={() => setNotice(null)}>
            ×
          </button>
        </Alert>
      ) : null}
      {!wide ? (
        <label className="flex flex-col gap-1 text-sm font-medium">
          Column
          <Select value={selectedColumn ?? columns[0]?.id} onChange={(e) => setSelectedColumn(e.target.value)}>
            {columns.map((c) => (
              <option key={c.id} value={c.id}>
                {c.name} ({c.total})
              </option>
            ))}
          </Select>
        </label>
      ) : null}
      {totalCards === 0 ? (
        <EmptyState title="The board is empty">
          {canWrite ? "Use the Create button to add the first item. It will appear in the first column." : "Nothing has been added yet."}
        </EmptyState>
      ) : null}
      <DndContext
        sensors={canWrite ? sensors : []}
        collisionDetection={closestCorners}
        onDragStart={onDragStart}
        onDragOver={onDragOver}
        onDragEnd={onDragEnd}
        onDragCancel={() => {
          lastDragEnd.current = Date.now();
          setActiveId(null);
          setItems(itemsOf(data));
        }}
        accessibility={{
          screenReaderInstructions: {
            draggable: "To pick up a card, press space or enter. Use the arrow keys to move it, then press space or enter to drop it, or escape to cancel.",
          },
        }}
      >
        <div className={cn("flex gap-3", wide && "overflow-x-auto pb-2")}>
          {visibleColumns.map((column) => (
            <BoardColumn
              key={column.id}
              column={column}
              ids={items[column.id] ?? []}
              issues={issues}
              columns={columns}
              canWrite={canWrite}
              onMoveTo={moveTo}
              justDragged={justDragged}
              onLoadMore={column.total > column.issue_ids.length ? () => setLimit((l) => l + PAGE) : undefined}
              wide={wide}
            />
          ))}
        </div>
        <DragOverlay>{activeIssue ? <CardBody issue={activeIssue} dragging /> : null}</DragOverlay>
      </DndContext>
    </div>
  );
}

function BoardColumn({
  column,
  ids,
  issues,
  columns,
  canWrite,
  onMoveTo,
  justDragged,
  onLoadMore,
  wide,
}: {
  column: Column;
  ids: string[];
  issues: Map<string, Issue>;
  columns: Column[];
  canWrite: boolean;
  onMoveTo: (issue: Issue, statusId: string) => void;
  justDragged: () => boolean;
  onLoadMore?: () => void;
  wide: boolean;
}) {
  const { setNodeRef, isOver } = useDroppable({ id: column.id });
  return (
    <section
      aria-label={`${column.name} column`}
      className={cn("flex shrink-0 flex-col gap-2 rounded-md bg-muted p-2", wide ? "max-w-[32rem] min-w-64 flex-1 basis-72" : "w-full", isOver && "ring-2 ring-ring")}
    >
      <h2 className="flex items-center justify-between px-1 pt-1 text-xs font-semibold uppercase tracking-wide text-muted-foreground">
        <span>{column.name}</span>
        <span>{column.total}</span>
      </h2>
      <SortableContext id={column.id} items={ids} strategy={verticalListSortingStrategy}>
        <ul ref={setNodeRef} className="flex min-h-16 flex-col gap-2" data-testid={`column-${column.name}`}>
          {ids.map((id) => {
            const issue = issues.get(id);
            return issue ? (
              <SortableCard key={id} issue={issue} columns={columns} canWrite={canWrite} onMoveTo={onMoveTo} justDragged={justDragged} />
            ) : null;
          })}
        </ul>
      </SortableContext>
      {onLoadMore ? (
        <Button variant="ghost" size="sm" onClick={onLoadMore}>
          Load more
        </Button>
      ) : null}
    </section>
  );
}

function SortableCard({
  issue,
  columns,
  canWrite,
  onMoveTo,
  justDragged,
}: {
  issue: Issue;
  columns: Column[];
  canWrite: boolean;
  onMoveTo: (issue: Issue, statusId: string) => void;
  justDragged: () => boolean;
}) {
  const router = useRouter();
  const { attributes, listeners, setNodeRef, transform, transition, isDragging } = useSortable({ id: issue.id, disabled: !canWrite });
  return (
    <li
      ref={setNodeRef}
      style={{ transform: CSS.Transform.toString(transform), transition }}
      className={cn(canWrite ? "cursor-grab active:cursor-grabbing" : "cursor-pointer", isDragging && "opacity-40")}
      onClick={(e) => {
        // The title link and the "Move to…" menu handle their own clicks.
        if ((e.target as HTMLElement).closest("a, select, button")) return;
        if (!justDragged()) router.push(`/i/${issue.key}`);
      }}
      data-testid={`card-${issue.key}`}
      {...attributes}
      {...listeners}
      aria-roledescription="card"
      aria-label={`${issue.key} ${issue.title}`}
    >
      <CardBody
        issue={issue}
        onTitleClick={(e) => {
          if (justDragged()) e.preventDefault();
        }}
        moveMenu={
          canWrite ? (
            <ChoiceSelect
              aria-label={`Move ${issue.key} to…`}
              value=""
              className="h-7 w-auto border-0 bg-transparent px-1 py-0 text-xs text-muted-foreground shadow-none"
              onPointerDown={(e) => e.stopPropagation()}
              onKeyDown={(e) => e.stopPropagation()}
              onChoose={(statusId) => statusId && onMoveTo(issue, statusId)}
            >
              <option value="">Move to…</option>
              {columns
                .filter((c) => c.id !== issue.status.id)
                .map((c) => (
                  <option key={c.id} value={c.id}>
                    {c.name}
                  </option>
                ))}
            </ChoiceSelect>
          ) : null
        }
      />
    </li>
  );
}

function CardBody({
  issue,
  moveMenu,
  dragging,
  onTitleClick,
}: {
  issue: Issue;
  moveMenu?: React.ReactNode;
  dragging?: boolean;
  onTitleClick?: (e: React.MouseEvent<HTMLAnchorElement>) => void;
}) {
  return (
    <div className={cn("flex flex-col gap-1.5 rounded-[3px] bg-card px-3 py-2.5 text-sm shadow-[0_1px_1px_rgba(9,30,66,0.25),0_0_1px_rgba(9,30,66,0.31)] hover:bg-muted/60 dark:border", dragging && "rotate-1 shadow-lg")}>
      <Link
        href={`/i/${issue.key}`}
        className="font-medium leading-snug hover:underline"
        onClick={onTitleClick}
        draggable={false}
      >
        {issue.title}
      </Link>
      <RepeatLine recurrence={issue.recurrence} repeatOf={issue.repeat_of} />
      {issue.labels.length ? (
        <div className="flex flex-wrap gap-1">
          {issue.labels.map((label) => (
            <LabelChip key={label.id} label={label} />
          ))}
        </div>
      ) : null}
      <div className="flex flex-wrap items-center gap-x-2 gap-y-1 text-xs text-muted-foreground">
        <TypeIcon type={issue.type} />
        <span className="whitespace-nowrap font-mono">{issue.key}</span>
        <PriorityIcon priority={issue.priority} />
        <DueDate due={issue.due_date} category={issue.status.category} />
        <span className="ml-auto flex min-w-0 items-center gap-1">
          {moveMenu}
          {issue.assignee ? (
            <span title={issue.assignee.display_name}>
              <Avatar name={issue.assignee.display_name} />
            </span>
          ) : null}
        </span>
      </div>
    </div>
  );
}
