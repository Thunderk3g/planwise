"use client";

import Link from "next/link";
import { useSearchParams } from "next/navigation";
import { useState } from "react";

import { Field, PasswordInput } from "@/components/form";
import { SystemStatus } from "@/components/system-status";
import { Alert } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { apiPost, errorText } from "@/lib/api";
import { safeNext } from "@/lib/fragment";

import { AuthCard } from "../auth-card";

export default function LoginPage() {
  const params = useSearchParams();
  const [email, setEmail] = useState("");
  const [password, setPassword] = useState("");
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  async function submit(event: React.FormEvent) {
    event.preventDefault();
    setBusy(true);
    setError(null);
    try {
      await apiPost("/auth/login", { email, password }, { retryAfterSignIn: false });
      // A full page load, not a client-side move: the tab starts clean, so nothing cached for
      // whoever used it before (their name, menus, figures) can be shown to this person.
      window.location.assign(safeNext(params.get("next")));
    } catch (err) {
      setError(errorText(err));
      setBusy(false);
    }
  }

  return (
    <div className="flex flex-col gap-6">
      <AuthCard title="Sign in" description="Use the email address your invite was sent to.">
        <form onSubmit={submit} className="flex flex-col gap-4">
          {error ? <Alert variant="destructive">{error}</Alert> : null}
          <Field label="Email">
            {(props) => (
              <Input {...props} type="email" autoComplete="username" value={email} onChange={(e) => setEmail(e.target.value)} required autoFocus />
            )}
          </Field>
          <Field label="Password">
            {(props) => (
              <PasswordInput {...props} autoComplete="current-password" value={password} onChange={(e) => setPassword(e.target.value)} required />
            )}
          </Field>
          <Button type="submit" size="lg" disabled={busy}>
            {busy ? "Signing in…" : "Sign in"}
          </Button>
          <Button asChild variant="link" className="h-auto self-center p-0 text-muted-foreground">
            <Link href="/reset">Forgot your password?</Link>
          </Button>
        </form>
      </AuthCard>
      <p className="text-center text-sm text-muted-foreground">New here? Ask a Planwise admin to invite you.</p>
      <SystemStatus />
    </div>
  );
}
