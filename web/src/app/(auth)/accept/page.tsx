"use client";

import { useQuery } from "@tanstack/react-query";
import { useState } from "react";

import { Alert } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import { Field, Input, PasswordInput } from "@/components/ui/input";
import { apiPost, errorText, fieldErrors } from "@/lib/api";
import { formatDateTime } from "@/lib/format";
import { useFragmentToken } from "@/lib/fragment";

export default function AcceptInvitePage() {
  const token = useFragmentToken();
  const invite = useQuery({
    queryKey: ["invite", token],
    queryFn: () =>
      apiPost<{ email: string; expires_at: string; invited_by: string | null }>(
        "/auth/invites/inspect",
        { token },
        { retryAfterSignIn: false },
      ),
    enabled: !!token,
    retry: false,
  });
  const [name, setName] = useState("");
  const [password, setPassword] = useState("");
  const [confirm, setConfirm] = useState("");
  const [errors, setErrors] = useState<Record<string, string>>({});
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  async function submit(event: React.FormEvent) {
    event.preventDefault();
    if (password !== confirm) {
      setErrors({ confirm: "The two passwords don't match." });
      return;
    }
    setBusy(true);
    setErrors({});
    setError(null);
    try {
      await apiPost(
        "/auth/invites/accept",
        { token, display_name: name, password },
        { retryAfterSignIn: false },
      );
      window.history.replaceState(null, "", "/accept");
      // A full page load, so the tab starts clean for this person (see the sign-in page).
      // eslint-disable-next-line @next/next/no-location-assign-relative-destination -- on purpose: drops every cached answer
      window.location.assign("/");
    } catch (err) {
      setErrors(fieldErrors(err));
      setError(errorText(err));
      setBusy(false);
    }
  }

  if (!token) {
    return <Alert tone="danger">This page needs the full invite link. Open the link from your invite again.</Alert>;
  }
  if (invite.isPending) return <p role="status">Checking your invite…</p>;
  if (invite.error) return <Alert tone="danger">{errorText(invite.error)}</Alert>;

  return (
    <Card>
      <CardHeader>
        <CardTitle as="h1">Welcome to Planwise</CardTitle>
        <p className="text-sm text-muted-foreground">
          {invite.data.invited_by ? `${invite.data.invited_by} invited you. ` : ""}Choose your name
          and a password for <strong>{invite.data.email}</strong>. This invite works until{" "}
          {formatDateTime(invite.data.expires_at)}.
        </p>
      </CardHeader>
      <CardContent>
        <form onSubmit={submit} className="flex flex-col gap-4">
          {error && !Object.keys(errors).length ? <Alert tone="danger">{error}</Alert> : null}
          <Field label="Your name" hint="As your colleagues know you." error={errors.display_name}>
            {(props) => (
              <Input {...props} value={name} onChange={(e) => setName(e.target.value)} required autoComplete="name" autoFocus />
            )}
          </Field>
          <Field label="Password" hint="At least 10 characters. A short sentence works well." error={errors.password}>
            {(props) => (
              <PasswordInput {...props} autoComplete="new-password" value={password} onChange={(e) => setPassword(e.target.value)} required />
            )}
          </Field>
          <Field label="Type the password again" error={errors.confirm}>
            {(props) => (
              <PasswordInput {...props} autoComplete="new-password" value={confirm} onChange={(e) => setConfirm(e.target.value)} required />
            )}
          </Field>
          <Button type="submit" size="lg" disabled={busy}>
            {busy ? "Creating your account…" : "Create my account"}
          </Button>
        </form>
      </CardContent>
    </Card>
  );
}
