"use client";

/**
 * The signed-in person, plus everything that keeps a session honest (architecture.md 4.2):
 * - activity (typing, pointer, scrolling) is reported at most once a minute;
 * - a warning 2 minutes before the idle limit, with "Stay signed in";
 * - a warning 10 minutes before the 8-hour limit (cannot be extended);
 * - a sign-in dialog when the session ends, after which a failed write is sent again;
 * - a "Planwise was updated" banner when the server's build changes;
 * - when the browser's session turns out to belong to someone else (another tab signed in
 *   with a different account), everything cached for the first person is dropped and the
 *   app starts again for the new one.
 */
import { useQuery, useQueryClient, type QueryClient } from "@tanstack/react-query";
import { usePathname, useRouter } from "next/navigation";
import { createContext, Fragment, useCallback, useContext, useEffect, useRef, useState, type ReactNode } from "react";

import { Field, FormActions, PasswordInput } from "@/components/form";
import { Modal } from "@/components/modal";
import { Alert, AlertActions } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { Spinner } from "@/components/ui/spinner";
import {
  ApiError,
  apiGet,
  apiPost,
  currentUserId,
  errorText,
  onAccountChanged,
  onDeadlines,
  onSignInNeeded,
  reportAccountChanged,
  setSession,
  signedInAgain,
  signInCancelled,
} from "@/lib/api";
import { clearDrafts } from "@/lib/drafts";
import { formatTime, setOfficeTimeZone } from "@/lib/format";
import type { Me } from "@/lib/types";

const SessionContext = createContext<{ me: Me; signOut: () => Promise<void> } | null>(null);

export function useMe(): Me {
  const value = useContext(SessionContext);
  if (!value) throw new Error("useMe outside SessionProvider");
  return value.me;
}

export function useSignOut(): () => Promise<void> {
  const value = useContext(SessionContext);
  if (!value) throw new Error("useSignOut outside SessionProvider");
  return value.signOut;
}

/**
 * Forget everything this tab holds about the signed-in person: the CSRF token and every
 * cached answer. Every way out of an account (sign out, "Sign in as someone else") goes
 * through here, so the next person never sees the previous person's screens.
 */
export function resetClientState(queryClient: QueryClient) {
  setSession(null, null);
  queryClient.clear();
}

const ACTIVITY_INTERVAL = 60_000;
const IDLE_WARNING = 2 * 60_000;
const ABSOLUTE_WARNING = 10 * 60_000;

export function SessionProvider({ children }: { children: ReactNode }) {
  const router = useRouter();
  const pathname = usePathname();
  const queryClient = useQueryClient();
  const firstBuild = useRef<string | null>(null);
  const [updated, setUpdated] = useState(false);
  const [switched, setSwitched] = useState<{ writeRefused: boolean } | null>(null);

  const meQuery = useQuery({
    queryKey: ["me"],
    queryFn: async () => {
      const fresh = await apiGet<Me>("/auth/me");
      // Before anything is drawn: "today" on every screen is the office's day.
      setOfficeTimeZone(fresh.time_zone);
      const before = currentUserId();
      if (before !== null && before !== fresh.user.id) {
        // Another tab signed in as someone else. Nothing fetched for the first person may be
        // shown to the new one: drop it all before this answer reaches the screen.
        setSession(fresh.csrf_token, fresh.user.id);
        queryClient.removeQueries({ predicate: (query) => query.queryKey[0] !== "me" });
        reportAccountChanged({ previousUserId: before, userId: fresh.user.id, writeRefused: false });
      }
      return fresh;
    },
    retry: false,
    refetchInterval: 5 * 60_000,
    refetchOnWindowFocus: true,
  });
  const me = meQuery.data;

  useEffect(() => {
    if (!me) return;
    setSession(me.csrf_token, me.user.id);
    if (firstBuild.current === null) firstBuild.current = me.build;
    else if (firstBuild.current !== me.build) setUpdated(true);
  }, [me]);

  useEffect(
    () =>
      onAccountChanged((change) => {
        setSwitched((previous) => ({ writeRefused: change.writeRefused || (previous?.writeRefused ?? false) }));
        // A write was refused because the session is someone else's: load that account now.
        if (change.writeRefused) void queryClient.invalidateQueries({ queryKey: ["me"] });
      }),
    [queryClient],
  );

  const loadError = meQuery.error;
  useEffect(() => {
    if (loadError instanceof ApiError && loadError.status === 401 && !me) {
      // With the query string, so filters in the address are still there after signing in.
      router.replace(`/login?next=${encodeURIComponent(pathname + window.location.search)}`);
    }
  }, [loadError, me, pathname, router]);

  const signOut = useCallback(async () => {
    try {
      await apiPost("/auth/logout", undefined, { retryAfterSignIn: false });
    } catch {
      // Already signed out: carry on.
    }
    if (me) clearDrafts(me.user.id);
    resetClientState(queryClient);
    router.replace("/login");
  }, [me, queryClient, router]);

  if (!me) {
    return (
      <main className="flex min-h-dvh items-center justify-center p-6">
        {loadError && !(loadError instanceof ApiError && loadError.status === 401) ? (
          <Alert variant="destructive" className="max-w-md">
            <p>{errorText(loadError)}</p>
            <AlertActions>
              <Button size="sm" variant="outline" onClick={() => meQuery.refetch()}>
                Try again
              </Button>
            </AlertActions>
          </Alert>
        ) : (
          <p className="flex items-center gap-2 text-muted-foreground" role="status">
            <Spinner aria-hidden="true" role={undefined} aria-label={undefined} />
            Loading Planwise…
          </p>
        )}
      </main>
    );
  }

  return (
    <SessionContext.Provider value={{ me, signOut }}>
      {updated ? (
        <div role="status" className="flex flex-wrap items-center justify-center gap-x-3 gap-y-1.5 bg-primary px-4 py-2 text-center text-sm text-primary-foreground print:hidden">
          Planwise was updated. Reload to get the new version; your unsaved text is kept.
          <Button size="sm" variant="secondary" onClick={() => window.location.reload()}>
            Reload
          </Button>
        </div>
      ) : null}
      {switched ? (
        <div role="alert" className="flex flex-wrap items-center justify-center gap-3 bg-primary px-4 py-2 text-sm text-primary-foreground">
          {switched.writeRefused
            ? `This browser is now signed in as ${me.user.display_name}, so the change you just made in this tab was not saved.`
            : `This browser was signed in to another account, so this tab now shows Planwise for ${me.user.display_name}.`}
          <Button size="sm" variant="secondary" onClick={() => setSwitched(null)}>
            OK
          </Button>
        </div>
      ) : null}
      {/* Keyed by person: when the account changes, every screen starts again from nothing. */}
      <Fragment key={me.user.id}>
        {children}
        <SessionWatch me={me} />
      </Fragment>
    </SessionContext.Provider>
  );
}

function SessionWatch({ me }: { me: Me }) {
  const queryClient = useQueryClient();
  const [idleDeadline, setIdleDeadline] = useState(() => Date.parse(me.session.idle_deadline));
  const [absoluteDeadline, setAbsoluteDeadline] = useState(() => Date.parse(me.session.absolute_deadline));
  const [idleWarning, setIdleWarning] = useState(false);
  const [absoluteWarning, setAbsoluteWarning] = useState(false);
  const absoluteWarned = useRef(false);
  const [signIn, setSignIn] = useState<{ message: string } | null>(null);
  const lastActivitySent = useRef(0);

  useEffect(
    () =>
      onDeadlines(({ idle, absolute }) => {
        if (idle) setIdleDeadline(Date.parse(idle));
        if (absolute) setAbsoluteDeadline(Date.parse(absolute));
      }),
    [],
  );

  useEffect(
    () =>
      onSignInNeeded((error) => {
        setIdleWarning(false);
        setSignIn({ message: error.message });
      }),
    [],
  );

  const sendActivity = useCallback(async () => {
    lastActivitySent.current = Date.now();
    try {
      await apiPost("/auth/activity", undefined, { retryAfterSignIn: false });
    } catch {
      // A 401 opens the sign-in dialog through onSignInNeeded.
    }
  }, []);

  // Report real activity at most once a minute (GET requests never count).
  useEffect(() => {
    const onActivity = () => {
      if (signIn) return;
      if (Date.now() - lastActivitySent.current >= ACTIVITY_INTERVAL) void sendActivity();
    };
    const events = ["keydown", "pointerdown", "scroll", "touchstart"] as const;
    for (const name of events) window.addEventListener(name, onActivity, { passive: true, capture: true });
    return () => {
      for (const name of events) window.removeEventListener(name, onActivity, { capture: true });
    };
  }, [sendActivity, signIn]);

  // Check the deadlines every 10 seconds.
  useEffect(() => {
    const timer = window.setInterval(async () => {
      if (signIn) return;
      const now = Date.now();
      if (now >= absoluteDeadline) {
        setSignIn({ message: "For security, Planwise signs you out after 8 hours. Sign in again; your unsaved text is kept." });
        return;
      }
      if (now >= idleDeadline) {
        setSignIn({ message: "You were signed out after 30 minutes without activity. Sign in again; your unsaved text is kept." });
        return;
      }
      if (idleDeadline - now <= IDLE_WARNING && !idleWarning) {
        // Another tab may have kept the session alive: ask the server first.
        try {
          const current = await apiGet<{ idle_deadline: string; absolute_deadline: string }>("/auth/session");
          const idle = Date.parse(current.idle_deadline);
          setIdleDeadline(idle);
          if (idle - Date.now() <= IDLE_WARNING) setIdleWarning(true);
        } catch {
          // 401: the sign-in dialog opens.
        }
      }
      if (absoluteDeadline - now <= ABSOLUTE_WARNING && !absoluteWarned.current) {
        absoluteWarned.current = true;
        setAbsoluteWarning(true);
      }
    }, 10_000);
    return () => window.clearInterval(timer);
  }, [absoluteDeadline, idleDeadline, idleWarning, signIn]);

  return (
    <>
      <Modal
        open={idleWarning && !signIn}
        onClose={() => setIdleWarning(false)}
        title="Are you still there?"
        description={`To keep your work safe, Planwise will sign you out at ${formatTime(new Date(idleDeadline).toISOString())} unless you continue.`}
      >
        <FormActions>
          <Button
            onClick={async () => {
              setIdleWarning(false);
              await sendActivity();
            }}
          >
            Stay signed in
          </Button>
        </FormActions>
      </Modal>
      <Modal
        open={absoluteWarning && !signIn && !idleWarning}
        onClose={() => setAbsoluteWarning(false)}
        title="You'll be signed out soon"
        description={`For security, sessions end after 8 hours. You'll be signed out at ${formatTime(new Date(absoluteDeadline).toISOString())}. Save what you're working on; you can sign in again straight away.`}
      >
        <FormActions>
          <Button onClick={() => setAbsoluteWarning(false)}>OK</Button>
        </FormActions>
      </Modal>
      <SignInDialog
        open={signIn !== null}
        message={signIn?.message ?? ""}
        email={me.user.email}
        onDone={(fresh) => {
          setSignIn(null);
          setIdleWarning(false);
          absoluteWarned.current = false;
          setIdleDeadline(Date.parse(fresh.session.idle_deadline));
          setAbsoluteDeadline(Date.parse(fresh.session.absolute_deadline));
          queryClient.setQueryData(["me"], fresh);
          void queryClient.invalidateQueries();
        }}
      />
    </>
  );
}

function SignInDialog({
  open,
  message,
  email,
  onDone,
}: {
  open: boolean;
  message: string;
  email: string;
  onDone: (me: Me) => void;
}) {
  const router = useRouter();
  const queryClient = useQueryClient();
  const [password, setPassword] = useState("");
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  async function submit(event: React.FormEvent) {
    event.preventDefault();
    setBusy(true);
    setError(null);
    try {
      const fresh = await apiPost<Me>("/auth/login", { email, password }, { retryAfterSignIn: false });
      setSession(fresh.csrf_token, fresh.user.id);
      setPassword("");
      onDone(fresh);
      signedInAgain(fresh.user.id);
    } catch (err) {
      setError(errorText(err));
    } finally {
      setBusy(false);
    }
  }

  return (
    <Modal
      open={open}
      dismissible={false}
      onClose={() => undefined}
      title="Sign in to continue"
      description={message}
    >
      <form onSubmit={submit} className="flex flex-col gap-4">
        <p className="text-sm">
          Signing in as <strong>{email}</strong>
        </p>
        <Field label="Password" error={error}>
          {(props) => (
            <PasswordInput
              {...props}
              autoComplete="current-password"
              value={password}
              onChange={(e) => setPassword(e.target.value)}
              required
              autoFocus
            />
          )}
        </Field>
        <FormActions
          start={
            <Button
              variant="ghost"
              onClick={() => {
                signInCancelled();
                // The next person must not be shown anything this person loaded.
                resetClientState(queryClient);
                router.replace("/login");
              }}
            >
              Sign in as someone else
            </Button>
          }
        >
          <Button type="submit" disabled={busy || !password}>
            {busy ? "Signing in…" : "Sign in"}
          </Button>
        </FormActions>
      </form>
    </Modal>
  );
}
