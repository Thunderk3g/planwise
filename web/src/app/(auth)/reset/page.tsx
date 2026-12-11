"use client";

import Link from "next/link";
import { useState } from "react";

import { Alert } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import { Field, Input, PasswordInput } from "@/components/ui/input";
import { apiPost, errorText, fieldErrors } from "@/lib/api";
import { useFragmentToken } from "@/lib/fragment";

export default function ResetPage() {
  const token = useFragmentToken();
  return token ? <ChooseNewPassword token={token} /> : <RequestLink />;
}

function RequestLink() {
  const [email, setEmail] = useState("");
  const [message, setMessage] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  async function submit(event: React.FormEvent) {
    event.preventDefault();
    setBusy(true);
    setError(null);
    try {
      const result = await apiPost<{ message: string }>(
        "/auth/password-reset/request",
        { email },
        { retryAfterSignIn: false },
      );
      setMessage(result.message);
    } catch (err) {
      setError(errorText(err));
    } finally {
      setBusy(false);
    }
  }

  return (
    <Card>
      <CardHeader>
        <CardTitle as="h1">Reset your password</CardTitle>
      </CardHeader>
      <CardContent>
        {message ? (
          <div className="flex flex-col gap-4">
            <Alert tone="success">{message}</Alert>
            <Link href="/login" className="text-sm underline">
              Back to sign in
            </Link>
          </div>
        ) : (
          <form onSubmit={submit} className="flex flex-col gap-4">
            {error ? <Alert tone="danger">{error}</Alert> : null}
            <Field label="Email">
              {(props) => (
                <Input {...props} type="email" value={email} onChange={(e) => setEmail(e.target.value)} required autoFocus />
              )}
            </Field>
            <Button type="submit" disabled={busy}>
              Send me a reset link
            </Button>
            <Link href="/login" className="text-center text-sm text-muted-foreground underline">
              Back to sign in
            </Link>
          </form>
        )}
      </CardContent>
    </Card>
  );
}

function ChooseNewPassword({ token }: { token: string }) {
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
      await apiPost("/auth/password-reset/complete", { token, password }, { retryAfterSignIn: false });
      window.history.replaceState(null, "", "/reset");
      // A full page load, so the tab starts clean for this person (see the sign-in page).
      // eslint-disable-next-line @next/next/no-location-assign-relative-destination -- on purpose: drops every cached answer
      window.location.assign("/");
    } catch (err) {
      setErrors(fieldErrors(err));
      setError(errorText(err));
      setBusy(false);
    }
  }

  return (
    <Card>
      <CardHeader>
        <CardTitle as="h1">Choose a new password</CardTitle>
        <p className="text-sm text-muted-foreground">You&apos;ll be signed out on every other device.</p>
      </CardHeader>
      <CardContent>
        <form onSubmit={submit} className="flex flex-col gap-4">
          {error && !Object.keys(errors).length ? <Alert tone="danger">{error}</Alert> : null}
          <Field label="New password" hint="At least 10 characters." error={errors.password}>
            {(props) => (
              <PasswordInput {...props} autoComplete="new-password" value={password} onChange={(e) => setPassword(e.target.value)} required autoFocus />
            )}
          </Field>
          <Field label="Type it again" error={errors.confirm}>
            {(props) => (
              <PasswordInput {...props} autoComplete="new-password" value={confirm} onChange={(e) => setConfirm(e.target.value)} required />
            )}
          </Field>
          <Button type="submit" disabled={busy}>
            Save my new password
          </Button>
        </form>
      </CardContent>
    </Card>
  );
}
