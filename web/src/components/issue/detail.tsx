"use client";

import type { ReactNode } from "react";

import { Field, type FieldControlProps } from "@/components/form";

/**
 * One fact in the Details panel of an item: a small grey label and, under it, either a
 * control that saves as soon as it changes or the value as text.
 *
 * - A control: pass a function and spread its argument on the control, so the label is tied
 *   to it: <Detail label="Due date">{(props) => <Input {...props} type="date" />}</Detail>
 * - A value, or something with more than one control: pass it as ordinary children. It is
 *   announced as a group named by the label.
 */
export function Detail({ label, children }: { label: string; children: ReactNode | ((props: FieldControlProps) => ReactNode) }) {
  if (typeof children === "function") {
    return (
      <Field compact label={label}>
        {children}
      </Field>
    );
  }
  return (
    <div role="group" aria-label={label} data-slot="detail" className="flex min-w-0 flex-col gap-1">
      <span className="text-xs leading-snug font-medium text-muted-foreground">{label}</span>
      <div className="text-sm break-words">{children}</div>
    </div>
  );
}
