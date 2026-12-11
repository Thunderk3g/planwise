"use client";

/**
 * Your settings, in the help portal: how Planwise emails you and your password. The same two
 * forms, with the same requests, as the staff page (app/(app)/settings/page.tsx), worded for
 * someone who only raises requests.
 */
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";

import { CheckboxField, Field, PasswordInput } from "@/components/form";
import { ErrorState, PageHeader } from "@/components/page";
import { useMe } from "@/components/session";
import { SettingsLayout, SettingsSection } from "@/components/settings";
import { Alert } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import { Skeleton } from "@/components/ui/skeleton";
import { apiGet, apiPost, apiPut, errorText, fieldErrors } from "@/lib/api";
import { notify } from "@/lib/notify";
import type { Prefs } from "@/lib/types";

export default function PortalSettingsPage() {
  const me = useMe();
  return (
    <>
      <PageHeader title="Your settings" description={`${me.user.display_name} · ${me.user.email}`} />
      <SettingsLayout>
        <NotificationSettings />
        <PasswordSettings />
      </SettingsLayout>
    </>
  );
}

const EMAIL_MODES: { value: Prefs["email_mode"]; label: string }[] = [
  { value: "immediate", label: "Right away, for each update" },
  { value: "daily", label: "Once a day, as a summary at 08:00" },
  { value: "off", label: "Never" },
];

function NotificationSettings() {
  const me = useMe();
  const queryClient = useQueryClient();
  const prefs = useQuery({ queryKey: ["prefs"], queryFn: () => apiGet<Prefs>("/me/preferences") });
  // These save the moment they change, so there is no Save button: a toast confirms it.
  const save = useMutation({
    mutationFn: (next: Prefs) => apiPut<Prefs>("/me/preferences", next),
    onSuccess: (data) => {
      queryClient.setQueryData(["prefs"], data);
      notify.success("Notification settings saved.");
    },
  });
  // People who only use the portal are never @mentioned, so they are not asked about it.
  const staff = me.user.account_type !== "requester";
  return (
    <SettingsSection
      title="Email updates"
      description={
        <>
          Replies and updates on your requests always show under the bell at the top of the page. Choose whether we also
          email them to you.
          {me.smtp_configured ? "" : " (Email isn't set up on this server yet, so this applies once it is.)"}
        </>
      }
    >
      {prefs.isPending ? (
        <div role="status" aria-busy="true" className="flex flex-col gap-4">
          <span className="sr-only">Loading your notification settings</span>
          <Skeleton className="h-4 w-20" />
          <Skeleton className="h-9 w-full" />
        </div>
      ) : prefs.error ? (
        <ErrorState error={prefs.error} onRetry={() => void prefs.refetch()} />
      ) : (
        <>
          <Field label="Email me">
            {(props) => (
              <Select
                value={prefs.data.email_mode}
                disabled={save.isPending}
                onValueChange={(value) => save.mutate({ ...prefs.data, email_mode: value as Prefs["email_mode"] })}
              >
                <SelectTrigger {...props}>
                  <SelectValue />
                </SelectTrigger>
                <SelectContent>
                  {EMAIL_MODES.map((mode) => (
                    <SelectItem key={mode.value} value={mode.value}>
                      {mode.label}
                    </SelectItem>
                  ))}
                </SelectContent>
              </Select>
            )}
          </Field>
          {staff ? (
            <CheckboxField
              label="Email me right away when someone @mentions me, even with the daily summary"
              checked={prefs.data.mentions_immediately}
              disabled={prefs.data.email_mode === "off" || save.isPending}
              onCheckedChange={(mentions_immediately) => save.mutate({ ...prefs.data, mentions_immediately })}
            />
          ) : null}
          {save.error ? <Alert variant="destructive">{errorText(save.error)}</Alert> : null}
        </>
      )}
    </SettingsSection>
  );
}

function PasswordSettings() {
  const [current, setCurrent] = useState("");
  const [next, setNext] = useState("");
  const change = useMutation({
    mutationFn: () => apiPost("/auth/password", { current_password: current, new_password: next }),
    onSuccess: () => {
      setCurrent("");
      setNext("");
      notify.success("Password changed.");
    },
  });
  const errors = fieldErrors(change.error);
  return (
    <SettingsSection
      title="Password"
      description="Choose a new password for signing in. Changing it signs you out on your other devices."
      onSubmit={() => change.mutate()}
      footer={
        <Button type="submit" disabled={change.isPending}>
          {change.isPending ? "Changing…" : "Change password"}
        </Button>
      }
    >
      <Field label="Current password" error={errors.current_password}>
        {(props) => <PasswordInput {...props} autoComplete="current-password" value={current} onChange={(e) => setCurrent(e.target.value)} required />}
      </Field>
      <Field label="New password" hint="At least 10 characters." error={errors.password ?? errors.new_password}>
        {(props) => <PasswordInput {...props} autoComplete="new-password" value={next} onChange={(e) => setNext(e.target.value)} required />}
      </Field>
      {change.error && !Object.keys(errors).length ? <Alert variant="destructive">{errorText(change.error)}</Alert> : null}
      {change.isSuccess ? <Alert variant="success">Password changed.</Alert> : null}
    </SettingsSection>
  );
}
