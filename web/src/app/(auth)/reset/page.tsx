"use client";

import { ArrowLeftIcon } from "lucide-react";
import Link from "next/link";
import { useState } from "react";

import { Field, PasswordInput } from "@/components/form";
import { Alert } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { apiPost, errorText, fieldErrors } from "@/lib/api";
import { useFragmentToken } from "@/lib/fragment";

import { AuthCard } from "../auth-card";

export default function ResetPage() {
  const token = useFragmentToken();
  return token ? <ChooseNewPassword token={token} /> : <RequestLink />;
}

function BackToSignIn() {
  return (
    <Button asChild variant="link" className="h-auto self-center p-0 text-muted-foreground">
      <Link href="/login">
        <ArrowLeftIcon aria-hidden />
        Back to sign in
      </Link>
    </Button>
  );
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
    <AuthCard title="Reset your password" description={message ? undefined : "Type the email you sign in with. We'll send a link to choose a new password."}>
      {message ? (
        <div className="flex flex-col gap-4">
          <Alert variant="success">{message}</Alert>
          <BackToSignIn />
        </div>
      ) : (
        <form onSubmit={submit} className="flex flex-col gap-4">
          {error ? <Alert variant="destructive">{error}</Alert> : null}
          <Field label="Email">
            {(props) => <Input {...props} type="email" autoComplete="username" value={email} onChange={(e) => setEmail(e.target.value)} required autoFocus />}
          </Field>
          <Button type="submit" size="lg" disabled={busy}>
            {busy ? "Sending…" : "Send me a reset link"}
          </Button>
          <BackToSignIn />
        </form>
      )}
    </AuthCard>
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
    <AuthCard title="Choose a new password" description="You'll be signed out on every other device.">
      <form onSubmit={submit} className="flex flex-col gap-4">
        {error && !Object.keys(errors).length ? <Alert variant="destructive">{error}</Alert> : null}
        <Field label="New password" hint="At least 10 characters." error={errors.password}>
          {(props) => <PasswordInput {...props} autoComplete="new-password" value={password} onChange={(e) => setPassword(e.target.value)} required autoFocus />}
        </Field>
        <Field label="Type it again" error={errors.confirm}>
          {(props) => <PasswordInput {...props} autoComplete="new-password" value={confirm} onChange={(e) => setConfirm(e.target.value)} required />}
        </Field>
        <Button type="submit" size="lg" disabled={busy}>
          {busy ? "Saving…" : "Save my new password"}
        </Button>
      </form>
    </AuthCard>
  );
}
