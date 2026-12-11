"use client";

/**
 * "Are you sure?" on the shadcn AlertDialog. It replaces window.confirm everywhere
 * (web/UI.md, "Confirming"). Two ways to use it:
 *
 *   // 1. One line, like window.confirm, from any event handler:
 *   const confirm = useConfirm();
 *   if (!(await confirm({ title: "Delete this comment?", confirmLabel: "Delete", destructive: true }))) return;
 *
 *   // 2. As a component, when the dialog should stay open while the request runs and show
 *   //    an error if it fails:
 *   <ConfirmDialog open={open} onOpenChange={setOpen} title="Delete MKT-4?" confirmLabel="Delete"
 *     destructive pending={remove.isPending} error={remove.error} onConfirm={() => remove.mutate()} />
 */
import * as React from "react";

import { Alert } from "@/components/ui/alert";
import {
  AlertDialog,
  AlertDialogCancel,
  AlertDialogContent,
  AlertDialogDescription,
  AlertDialogFooter,
  AlertDialogHeader,
  AlertDialogTitle,
} from "@/components/ui/alert-dialog";
import { Button } from "@/components/ui/button";
import { errorText } from "@/lib/api";

export type ConfirmOptions = {
  /** A question that names the thing: "Delete MKT-4?", not "Are you sure?". */
  title: React.ReactNode;
  /** What will happen, and whether it can be undone. */
  description?: React.ReactNode;
  /** The verb from the title: "Delete", "Remove", "Archive". Never "OK" or "Yes". */
  confirmLabel?: string;
  cancelLabel?: string;
  /** Red confirm button, for anything that deletes or cannot be undone. */
  destructive?: boolean;
};

export function ConfirmDialog({
  open,
  onOpenChange,
  title,
  description,
  confirmLabel = "Confirm",
  cancelLabel = "Cancel",
  destructive = false,
  pending = false,
  error,
  onConfirm,
  children,
}: ConfirmOptions & {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  /** The request is running: the confirm button is disabled and the dialog stays open. */
  pending?: boolean;
  /** Shown inside the dialog if the action failed. */
  error?: unknown;
  /** Runs the action. Close the dialog yourself when it succeeds (or use useConfirm). */
  onConfirm: () => void;
  /** Extra content between the description and the buttons (a choice, a note). */
  children?: React.ReactNode;
}) {
  return (
    <AlertDialog open={open} onOpenChange={(next) => (pending ? undefined : onOpenChange(next))}>
      <AlertDialogContent {...(description ? {} : { "aria-describedby": undefined })}>
        <AlertDialogHeader>
          <AlertDialogTitle>{title}</AlertDialogTitle>
          {description ? <AlertDialogDescription>{description}</AlertDialogDescription> : null}
        </AlertDialogHeader>
        {children}
        {error ? <Alert variant="destructive">{errorText(error)}</Alert> : null}
        <AlertDialogFooter>
          <AlertDialogCancel disabled={pending}>{cancelLabel}</AlertDialogCancel>
          {/* A plain Button, not AlertDialogAction: that one closes the dialog at once, before
              the request has finished or failed. */}
          <Button variant={destructive ? "destructive" : "default"} disabled={pending} onClick={onConfirm}>
            {confirmLabel}
          </Button>
        </AlertDialogFooter>
      </AlertDialogContent>
    </AlertDialog>
  );
}

type Pending = ConfirmOptions & { resolve: (ok: boolean) => void };

const ConfirmContext = React.createContext<((options: ConfirmOptions) => Promise<boolean>) | null>(null);

/** Mounted once in app/providers.tsx. */
export function ConfirmProvider({ children }: { children: React.ReactNode }) {
  const [current, setCurrent] = React.useState<Pending | null>(null);
  const confirm = React.useCallback(
    (options: ConfirmOptions) =>
      new Promise<boolean>((resolve) => {
        setCurrent((previous) => {
          previous?.resolve(false);
          return { ...options, resolve };
        });
      }),
    [],
  );
  const settle = (ok: boolean) => {
    current?.resolve(ok);
    setCurrent(null);
  };
  return (
    <ConfirmContext.Provider value={confirm}>
      {children}
      {current ? (
        <ConfirmDialog
          open
          onOpenChange={(next) => {
            if (!next) settle(false);
          }}
          title={current.title}
          description={current.description}
          confirmLabel={current.confirmLabel}
          cancelLabel={current.cancelLabel}
          destructive={current.destructive}
          onConfirm={() => settle(true)}
        />
      ) : null}
    </ConfirmContext.Provider>
  );
}

/** `await confirm({...})` resolves to true when the person confirms, false when they cancel. */
export function useConfirm() {
  const confirm = React.useContext(ConfirmContext);
  if (!confirm) throw new Error("useConfirm outside ConfirmProvider");
  return confirm;
}
