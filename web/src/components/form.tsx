"use client";

/**
 * Form building blocks on the shadcn Label, Input, Checkbox and Switch (see web/UI.md, "Forms"):
 * - Field: a label, one control, and a hint or an error, wired together for screen readers;
 * - PasswordInput: a password field with a show/hide button;
 * - CheckboxField and SwitchField: a tick box or a switch with its label and an optional hint;
 * - ChoiceCards: pick one of a few options, each with a line that explains it;
 * - FormSection: a titled group of fields inside a longer form;
 * - FormActions: the row of buttons at the end of a form.
 */
import { EyeIcon, EyeOffIcon } from "lucide-react";
import * as React from "react";

import { Checkbox } from "@/components/ui/checkbox";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { RadioGroup, RadioGroupItem } from "@/components/ui/radio-group";
import { Switch } from "@/components/ui/switch";
import { cn } from "@/lib/utils";

export type FieldControlProps = { id: string; "aria-invalid"?: boolean; "aria-describedby"?: string };

/**
 * A label, a control and an optional hint or error. The control is a function, so the id and
 * the aria attributes reach whatever is inside: an Input, a NativeSelect, a SelectTrigger, a
 * Textarea. An error replaces the hint and is announced when it appears.
 *
 * `compact` is the small grey label used for the facts in a side panel (the issue page).
 */
export function Field({
  label,
  hint,
  error,
  optional = false,
  compact = false,
  children,
  className,
}: {
  label: React.ReactNode;
  hint?: React.ReactNode;
  error?: string | null;
  /** Adds "(optional)" after the label, in grey. */
  optional?: boolean;
  compact?: boolean;
  children: (props: FieldControlProps) => React.ReactNode;
  className?: string;
}) {
  const id = React.useId();
  const describedBy = error ? `${id}-error` : hint ? `${id}-hint` : undefined;
  return (
    <div data-slot="field" className={cn("flex min-w-0 flex-col", compact ? "gap-1" : "gap-1.5", className)}>
      <Label htmlFor={id} className={cn(compact && "text-xs text-muted-foreground")}>
        {label}
        {/* The space is for the field's name ("Client (optional)"). A flex item drops it on screen, so the
            label's gap, narrowed to the width of a space, draws it. */}
        {optional ? <span className="-ml-1 font-normal text-muted-foreground"> (optional)</span> : null}
      </Label>
      {children({ id, "aria-invalid": error ? true : undefined, "aria-describedby": describedBy })}
      {error ? (
        <p id={`${id}-error`} role="alert" className="text-sm text-destructive">
          {error}
        </p>
      ) : hint ? (
        <p id={`${id}-hint`} className={cn("text-muted-foreground", compact ? "text-xs" : "text-sm")}>
          {hint}
        </p>
      ) : null}
    </div>
  );
}

/**
 * A password field with a show/hide (eye) button (F-01). The button's name avoids the word
 * "password" so the field's own label stays the only match for "Password".
 */
export function PasswordInput({ className, ...props }: Omit<React.ComponentProps<"input">, "type">) {
  const [visible, setVisible] = React.useState(false);
  return (
    <div className="relative">
      <Input type={visible ? "text" : "password"} className={cn("pr-10", className)} {...props} />
      <button
        type="button"
        onClick={() => setVisible((v) => !v)}
        aria-label={visible ? "Hide what you typed" : "Show what you typed"}
        aria-pressed={visible}
        title={visible ? "Hide" : "Show"}
        className="absolute inset-y-0 right-0 flex w-9 items-center justify-center rounded-r-md text-muted-foreground outline-none hover:text-foreground focus-visible:ring-[3px] focus-visible:ring-ring/50"
      >
        {visible ? <EyeIcon className="size-4" aria-hidden /> : <EyeOffIcon className="size-4" aria-hidden />}
      </button>
    </div>
  );
}

type ChoiceProps = {
  label: React.ReactNode;
  hint?: React.ReactNode;
  checked: boolean;
  onCheckedChange: (checked: boolean) => void;
  disabled?: boolean;
  className?: string;
};

/** A tick box with its label beside it and an optional line of help under the label. */
export function CheckboxField({ label, hint, checked, onCheckedChange, disabled, className }: ChoiceProps) {
  const id = React.useId();
  return (
    <div data-slot="checkbox-field" className={cn("flex items-start gap-2.5", className)}>
      <Checkbox
        id={id}
        checked={checked}
        disabled={disabled}
        aria-describedby={hint ? `${id}-hint` : undefined}
        onCheckedChange={(value) => onCheckedChange(value === true)}
        className="mt-0.5"
      />
      <div className="flex min-w-0 flex-col gap-0.5">
        <Label htmlFor={id} className="font-normal">
          {label}
        </Label>
        {hint ? (
          <p id={`${id}-hint`} className="text-sm text-muted-foreground">
            {hint}
          </p>
        ) : null}
      </div>
    </div>
  );
}

/** A switch for a setting that takes effect at once ("Only unread", "Show archived"). */
export function SwitchField({ label, hint, checked, onCheckedChange, disabled, className }: ChoiceProps) {
  const id = React.useId();
  return (
    <div data-slot="switch-field" className={cn("flex items-start gap-2.5", className)}>
      <Switch id={id} checked={checked} disabled={disabled} aria-describedby={hint ? `${id}-hint` : undefined} onCheckedChange={onCheckedChange} />
      <div className="flex min-w-0 flex-col gap-0.5">
        <Label htmlFor={id} className="min-h-5 font-normal">
          {label}
        </Label>
        {hint ? (
          <p id={`${id}-hint`} className="text-sm text-muted-foreground">
            {hint}
          </p>
        ) : null}
      </div>
    </div>
  );
}

export type Choice = { value: string; label: string; description?: React.ReactNode };

/**
 * Pick one of a few options, shown as cards with a line of explanation each (the "Start from"
 * templates of a new project). It is a radio group: arrow keys move between the cards.
 * For more than about six options, or options that need no explanation, use a Select.
 */
export function ChoiceCards({
  label,
  value,
  onValueChange,
  options,
  error,
  hint,
  className,
}: {
  /** The question, shown above the cards and read out as the group's name. */
  label: string;
  value: string;
  onValueChange: (value: string) => void;
  options: Choice[];
  error?: string | null;
  hint?: React.ReactNode;
  className?: string;
}) {
  const id = React.useId();
  return (
    <div data-slot="choice-cards" className="flex flex-col gap-1.5">
      <span id={`${id}-label`} className="text-sm leading-snug font-medium">
        {label}
      </span>
      <RadioGroup
        value={value}
        onValueChange={onValueChange}
        aria-labelledby={`${id}-label`}
        aria-describedby={error ? `${id}-error` : hint ? `${id}-hint` : undefined}
        className={cn("grid gap-2 sm:grid-cols-3", className)}
      >
        {options.map((option, index) => (
          <label
            key={option.value}
            htmlFor={`${id}-${index}`}
            className="flex cursor-pointer items-start gap-2.5 rounded-lg border p-3 hover:border-ring has-focus-visible:ring-[3px] has-focus-visible:ring-ring/50 has-data-[state=checked]:border-primary has-data-[state=checked]:bg-selected"
          >
            <RadioGroupItem id={`${id}-${index}`} value={option.value} className="mt-0.5" />
            <span className="flex min-w-0 flex-col gap-0.5">
              <span className="text-sm leading-snug font-semibold">{option.label}</span>
              {option.description ? <span className="text-xs text-muted-foreground">{option.description}</span> : null}
            </span>
          </label>
        ))}
      </RadioGroup>
      {error ? (
        <p id={`${id}-error`} role="alert" className="text-sm text-destructive">
          {error}
        </p>
      ) : hint ? (
        <p id={`${id}-hint`} className="text-sm text-muted-foreground">
          {hint}
        </p>
      ) : null}
    </div>
  );
}

/**
 * A titled group of fields inside a longer form or settings card: a small heading, an
 * optional line that says what the group is for, then the fields.
 */
export function FormSection({
  title,
  description,
  children,
  className,
}: {
  title: string;
  description?: React.ReactNode;
  children: React.ReactNode;
  className?: string;
}) {
  return (
    <fieldset data-slot="form-section" className={cn("flex min-w-0 flex-col gap-3", className)}>
      <legend className="mb-1 text-sm font-semibold">{title}</legend>
      {description ? <p className="-mt-1 text-sm text-muted-foreground">{description}</p> : null}
      {children}
    </fieldset>
  );
}

/**
 * The buttons at the end of a form or dialog. The main action goes last (on the right);
 * Cancel sits before it. On a phone they stack, main action on top. `start` holds a
 * secondary action kept apart on the left ("Discard", "Sign in as someone else").
 */
export function FormActions({ children, start, className }: { children: React.ReactNode; start?: React.ReactNode; className?: string }) {
  return (
    <div data-slot="form-actions" className={cn("flex flex-col-reverse gap-2 sm:flex-row sm:items-center sm:justify-end", className)}>
      {start ? <div className="flex flex-col-reverse gap-2 sm:mr-auto sm:flex-row">{start}</div> : null}
      {children}
    </div>
  );
}
