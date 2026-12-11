"use client";

import * as React from "react";

import { Dialog, DialogContent, DialogDescription, DialogHeader, DialogTitle } from "@/components/ui/dialog";
import { cn } from "@/lib/utils";

const SIZES = {
  sm: "sm:max-w-md",
  md: "sm:max-w-lg",
  lg: "sm:max-w-2xl",
  xl: "sm:max-w-3xl",
} as const;

/**
 * The usual dialog: a title, an optional line under it, then the content. It is the shadcn
 * Dialog with its parts already put together, for the common case of "open while this state
 * is set". Compose Dialog, DialogContent and friends yourself only for something unusual.
 *
 * - The content is mounted only while the dialog is open, so form state starts fresh.
 * - End the content with <FormActions> (components/form.tsx) for the buttons.
 * - `dismissible={false}` removes the close button and ignores Escape and outside clicks,
 *   for a step the person must finish (signing in again, a recording in progress).
 * - To ask "are you sure?", use ConfirmDialog or useConfirm instead.
 */
export function Modal({
  open,
  onClose,
  title,
  description,
  children,
  size = "md",
  className,
  dismissible = true,
}: {
  open: boolean;
  onClose: () => void;
  title: React.ReactNode;
  description?: React.ReactNode;
  children: React.ReactNode;
  size?: keyof typeof SIZES;
  className?: string;
  dismissible?: boolean;
}) {
  return (
    <Dialog
      open={open}
      onOpenChange={(next) => {
        if (!next && dismissible) onClose();
      }}
    >
      <DialogContent
        showCloseButton={dismissible}
        className={cn(SIZES[size], className)}
        // Without a description Radix warns unless told there is none on purpose.
        {...(description ? {} : { "aria-describedby": undefined })}
        onEscapeKeyDown={(event) => {
          if (!dismissible) event.preventDefault();
        }}
        onInteractOutside={(event) => {
          if (!dismissible) event.preventDefault();
        }}
      >
        <DialogHeader>
          <DialogTitle>{title}</DialogTitle>
          {description ? <DialogDescription>{description}</DialogDescription> : null}
        </DialogHeader>
        {children}
      </DialogContent>
    </Dialog>
  );
}
