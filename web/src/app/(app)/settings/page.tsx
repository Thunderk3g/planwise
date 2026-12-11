"use client";

import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";

import { ErrorState, Loading, PageHeader } from "@/components/page";
import { useMe } from "@/components/session";
import { Alert } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import { Field, PasswordInput } from "@/components/form";
import { NativeSelect } from "@/components/ui/native-select";
import { apiGet, apiPost, apiPut, errorText, fieldErrors } from "@/lib/api";
import type { Prefs } from "@/lib/types";

export default function SettingsPage() {
  const me = useMe();
  return (
    <>
      <PageHeader title="Your settings" description={`${me.user.display_name} · ${me.user.email}`} />
      <div className="grid gap-4 lg:grid-cols-2">
        <NotificationSettings />
        <PasswordSettings />
      </div>
    </>
  );
}

function NotificationSettings() {
  const me = useMe();
  const queryClient = useQueryClient();
  const prefs = useQuery({ queryKey: ["prefs"], queryFn: () => apiGet<Prefs>("/me/preferences") });
  const save = useMutation({
    mutationFn: (next: Prefs) => apiPut<Prefs>("/me/preferences", next),
    onSuccess: (data) => queryClient.setQueryData(["prefs"], data),
  });
  return (
    <Card>
      <CardHeader>
        <CardTitle>Notifications</CardTitle>
        <p className="text-sm text-muted-foreground">
          You always see notifications under the bell in Planwise. Choose whether Planwise also emails you.
          {me.smtp_configured ? "" : " (Email isn't set up on this server yet, so this applies once it is.)"}
        </p>
      </CardHeader>
      <CardContent>
        {prefs.isPending ? (
          <Loading />
        ) : prefs.error ? (
          <ErrorState error={prefs.error} />
        ) : (
          <div className="flex flex-col gap-4">
            <Field label="Email me">
              {(props) => (
                <NativeSelect
                  {...props}
                  value={prefs.data.email_mode}
                  onChange={(e) => save.mutate({ ...prefs.data, email_mode: e.target.value as Prefs["email_mode"] })}
                >
                  <option value="immediate">Right away, for each notification</option>
                  <option value="daily">Once a day, as a summary at 08:00</option>
                  <option value="off">Never</option>
                </NativeSelect>
              )}
            </Field>
            <label className="flex items-start gap-3 text-sm">
              <input
                type="checkbox"
                className="mt-0.5 h-4 w-4"
                checked={prefs.data.mentions_immediately}
                disabled={prefs.data.email_mode === "off"}
                onChange={(e) => save.mutate({ ...prefs.data, mentions_immediately: e.target.checked })}
              />
              Email me right away when someone @mentions me, even with the daily summary
            </label>
            {save.error ? <Alert variant="destructive">{errorText(save.error)}</Alert> : null}
            {save.isSuccess ? <Alert variant="success">Saved.</Alert> : null}
          </div>
        )}
      </CardContent>
    </Card>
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
    },
  });
  const errors = fieldErrors(change.error);
  return (
    <Card>
      <CardHeader>
        <CardTitle>Password</CardTitle>
        <p className="text-sm text-muted-foreground">Changing it signs you out on your other devices.</p>
      </CardHeader>
      <CardContent>
        <form
          className="flex flex-col gap-4"
          onSubmit={(e) => {
            e.preventDefault();
            change.mutate();
          }}
        >
          <Field label="Current password" error={errors.current_password}>
            {(props) => (
              <PasswordInput {...props} autoComplete="current-password" value={current} onChange={(e) => setCurrent(e.target.value)} required />
            )}
          </Field>
          <Field label="New password" hint="At least 10 characters." error={errors.password ?? errors.new_password}>
            {(props) => (
              <PasswordInput {...props} autoComplete="new-password" value={next} onChange={(e) => setNext(e.target.value)} required />
            )}
          </Field>
          {change.error && !Object.keys(errors).length ? <Alert variant="destructive">{errorText(change.error)}</Alert> : null}
          {change.isSuccess ? <Alert variant="success">Password changed.</Alert> : null}
          <div>
            <Button type="submit" disabled={change.isPending}>
              Change password
            </Button>
          </div>
        </form>
      </CardContent>
    </Card>
  );
}
