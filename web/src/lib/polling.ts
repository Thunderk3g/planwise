import { ApiError } from "@/lib/api";

const SLOWEST = 5 * 60_000;

/**
 * How often a polled query asks again. A failed poll must never stop the polling for good:
 * the bell, the reminder alerts and the board live for as long as the tab does, and a short
 * outage (an API restart during a deploy) would otherwise leave every open tab silently
 * out of date. While the server is failing the query asks less often (so an outage is not
 * made worse) and goes back to the normal pace after the first answer.
 *
 * Signed out is the one case that stops: the sign-in dialog is open, and signing in again
 * refetches everything, which starts the polling again.
 */
export function pollEvery(ms: number) {
  return (query: { state: { error: unknown; fetchFailureCount: number } }): number | false => {
    const { error, fetchFailureCount } = query.state;
    if (!error) return ms;
    if (error instanceof ApiError && error.status === 401) return false;
    return Math.min(SLOWEST, ms * 2 ** Math.max(1, fetchFailureCount));
  };
}
