/**
 * Browser-side API client. All data comes from /api/v1 on the same origin
 * (architecture.md 3.4). Errors follow the API's single error format.
 *
 * - Unsafe requests carry the CSRF token from /auth/me (architecture.md 4.2).
 * - On `csrf_invalid` the client refreshes the token and retries once, but only when the
 *   session still belongs to the same person: if another tab signed in as someone else, the
 *   write is refused (`different_user`) instead of being saved under the other account.
 * - When a write gets a 401, a sign-in dialog opens; after signing in as the same person,
 *   the write is sent again, so typed text is not lost.
 * - Every response's session deadlines are passed to the session watcher.
 * - A 429 `rate_limited` that asks for a short wait is waited out and sent once more; a
 *   longer wait is reported with `retryAfter`, so the caller can wait and say so.
 */
export class ApiError extends Error {
  constructor(
    readonly code: string,
    message: string,
    readonly status: number,
    readonly requestId: string | null,
    readonly details: Record<string, unknown> = {},
    /** Seconds the server asked to wait (Retry-After), when it said. */
    readonly retryAfter: number | null = null,
  ) {
    super(message);
    this.name = "ApiError";
  }

  /** "Reference: 7f3a2c" (architecture.md 9.5). */
  get reference(): string | null {
    return this.requestId ? this.requestId.slice(0, 6) : null;
  }
}

const FALLBACK_MESSAGE = "Planwise is having trouble right now. Try again in a minute.";
const UNSAFE = new Set(["POST", "PUT", "PATCH", "DELETE"]);
const SIGNED_OUT = new Set(["unauthenticated", "session_expired_idle", "session_expired_absolute"]);
/** A "too often" refusal that asks for at most this many seconds is waited out here. */
const SHORT_WAIT_SECONDS = 10;

function retryAfterOf(response: Response): number | null {
  const seconds = Number(response.headers.get("retry-after"));
  return Number.isFinite(seconds) && seconds > 0 ? seconds : null;
}

export function sleep(ms: number): Promise<void> {
  return new Promise((resolve) => setTimeout(resolve, ms));
}

type Deadlines = { idle: string | null; absolute: string | null };
/** The browser's session now belongs to `userId`, not to the person this tab was opened by. */
export type AccountChange = { previousUserId: string; userId: string; writeRefused: boolean };
type SignInWaiter = { resolve: (userId: string) => void; reject: (error: Error) => void };

const state: {
  csrf: string | null;
  userId: string | null;
  waiters: SignInWaiter[];
  signInListeners: Set<(error: ApiError) => void>;
  deadlineListeners: Set<(d: Deadlines) => void>;
  accountListeners: Set<(change: AccountChange) => void>;
} = {
  csrf: null,
  userId: null,
  waiters: [],
  signInListeners: new Set(),
  deadlineListeners: new Set(),
  accountListeners: new Set(),
};

export function setSession(csrf: string | null, userId: string | null) {
  state.csrf = csrf;
  state.userId = userId;
}

export function currentUserId() {
  return state.userId;
}

export function csrfToken() {
  return state.csrf;
}

/** Tell the session watcher (and sign-in dialog) about a 401 seen outside request(). */
export function reportSignedOut(error: ApiError) {
  for (const listener of state.signInListeners) listener(error);
}

/** The sign-in dialog subscribes here; it opens when a request finds the session gone. */
export function onSignInNeeded(listener: (error: ApiError) => void) {
  state.signInListeners.add(listener);
  return () => {
    state.signInListeners.delete(listener);
  };
}

export function onDeadlines(listener: (d: Deadlines) => void) {
  state.deadlineListeners.add(listener);
  return () => {
    state.deadlineListeners.delete(listener);
  };
}

/**
 * The session watcher subscribes here. It hears when the session cookie turns out to belong
 * to someone else (another tab signed in with a different account), so the tab can stop
 * showing the first person's data.
 */
export function onAccountChanged(listener: (change: AccountChange) => void) {
  state.accountListeners.add(listener);
  return () => {
    state.accountListeners.delete(listener);
  };
}

/** Tell the session watcher that the session now belongs to another account. */
export function reportAccountChanged(change: AccountChange) {
  for (const listener of state.accountListeners) listener(change);
}

function differentUser(): ApiError {
  return new ApiError("different_user", "You signed in as someone else, so this change was not saved.", 401, null);
}

/** Called by the sign-in dialog after a successful sign-in. */
export function signedInAgain(userId: string) {
  const waiters = state.waiters.splice(0);
  for (const waiter of waiters) waiter.resolve(userId);
}

/** Called when the person gives up on signing in again. */
export function signInCancelled() {
  const waiters = state.waiters.splice(0);
  for (const waiter of waiters) waiter.reject(new ApiError("unauthenticated", "Not signed in.", 401, null));
}

export async function toApiError(response: Response): Promise<ApiError> {
  const requestId = response.headers.get("x-request-id");
  const retryAfter = retryAfterOf(response);
  try {
    const body = (await response.json()) as {
      error?: {
        code?: string;
        message?: string;
        request_id?: string | null;
        details?: Record<string, unknown>;
      };
    };
    if (body.error?.code && body.error.message) {
      return new ApiError(
        body.error.code,
        body.error.message,
        response.status,
        body.error.request_id ?? requestId,
        body.error.details ?? {},
        retryAfter,
      );
    }
  } catch {
    // Not JSON: Caddy's "restarting" page or a network error page.
  }
  return new ApiError("unavailable", FALLBACK_MESSAGE, response.status, requestId, {}, retryAfter);
}

export type RequestOptions = {
  body?: unknown;
  /** Raw body (uploads); sent as-is. */
  raw?: BodyInit;
  headers?: Record<string, string>;
  signal?: AbortSignal;
  /** Return the Response instead of parsing JSON (ETags, downloads). */
  rawResponse?: boolean;
  /** Write requests: wait for sign-in and retry after a 401 (default true). */
  retryAfterSignIn?: boolean;
};

async function send(method: string, path: string, options: RequestOptions): Promise<Response> {
  const headers: Record<string, string> = { Accept: "application/json", ...options.headers };
  let body: BodyInit | undefined;
  if (options.raw !== undefined) {
    body = options.raw;
  } else if (options.body !== undefined) {
    headers["Content-Type"] = "application/json";
    body = JSON.stringify(options.body);
  }
  if (UNSAFE.has(method) && state.csrf) headers["X-CSRF-Token"] = state.csrf;
  try {
    return await fetch(`/api/v1${path}`, {
      method,
      headers,
      body,
      credentials: "same-origin",
      signal: options.signal,
    });
  } catch (error) {
    if (error instanceof DOMException && error.name === "AbortError") throw error;
    throw new ApiError("network", "Can't reach Planwise. Check your connection and try again.", 0, null);
  }
}

function publishDeadlines(response: Response) {
  const idle = response.headers.get("x-session-idle-deadline");
  const absolute = response.headers.get("x-session-absolute-deadline");
  if (idle || absolute) {
    for (const listener of state.deadlineListeners) listener({ idle, absolute });
  }
}

/**
 * Fetch a fresh CSRF token. When the session now belongs to someone other than `expectedUser`
 * the token is NOT taken (so no later write can go out under the other account either) and
 * `different_user` is thrown.
 */
async function refreshCsrf(expectedUser: string | null): Promise<boolean> {
  const response = await send("GET", "/auth/me", {});
  if (!response.ok) return false;
  const me = (await response.json()) as { csrf_token: string; user: { id: string } };
  if (expectedUser !== null && me.user.id !== expectedUser) {
    reportAccountChanged({ previousUserId: expectedUser, userId: me.user.id, writeRefused: true });
    throw differentUser();
  }
  setSession(me.csrf_token, me.user.id);
  return true;
}

function waitForSignIn(error: ApiError): Promise<string> {
  return new Promise((resolve, reject) => {
    state.waiters.push({ resolve, reject });
    for (const listener of state.signInListeners) listener(error);
  });
}

/**
 * For the one write that cannot go through `request` (a file upload, which needs progress
 * events): apply the same rules after a refusal. Resolves true when the write should be sent
 * once more: after a fresh CSRF token, or after the same person signed in again. Throws
 * `different_user` when the session now belongs to someone else.
 */
export async function recoverWrite(error: ApiError, userBefore: string | null): Promise<boolean> {
  if (error.status === 403 && error.code === "csrf_invalid") return refreshCsrf(userBefore);
  if (error.status !== 401 || !SIGNED_OUT.has(error.code)) return false;
  if (userBefore === null) {
    reportSignedOut(error);
    return false;
  }
  if ((await waitForSignIn(error)) !== userBefore) throw differentUser();
  return true;
}

export async function request<T>(method: string, path: string, options: RequestOptions = {}): Promise<T> {
  const userBefore = state.userId;
  let response = await send(method, path, options);
  publishDeadlines(response);

  if (response.status === 403 && UNSAFE.has(method)) {
    const error = await toApiError(response.clone());
    if (error.code === "csrf_invalid" && (await refreshCsrf(userBefore))) {
      response = await send(method, path, options);
      publishDeadlines(response);
    }
  }

  if (response.status === 429) {
    const error = await toApiError(response.clone());
    if (error.code === "rate_limited" && error.retryAfter !== null && error.retryAfter <= SHORT_WAIT_SECONDS) {
      await sleep(error.retryAfter * 1000 + 250);
      response = await send(method, path, options);
      publishDeadlines(response);
    }
  }

  if (response.status === 401) {
    const error = await toApiError(response);
    if (SIGNED_OUT.has(error.code)) {
      const retry = UNSAFE.has(method) && options.retryAfterSignIn !== false && userBefore !== null;
      if (!retry) {
        for (const listener of state.signInListeners) listener(error);
        throw error;
      }
      const userAfter = await waitForSignIn(error);
      if (userAfter !== userBefore) throw differentUser();
      response = await send(method, path, options);
      publishDeadlines(response);
    } else {
      throw error;
    }
  }

  if (options.rawResponse) return response as unknown as T;
  if (!response.ok && response.status !== 304) throw await toApiError(response);
  if (response.status === 204 || response.status === 304) return undefined as T;
  return (await response.json()) as T;
}

export const apiGet = <T>(path: string, options?: RequestOptions) => request<T>("GET", path, options);
export const apiPost = <T>(path: string, body?: unknown, options?: RequestOptions) =>
  request<T>("POST", path, { ...options, body });
export const apiPatch = <T>(path: string, body?: unknown, options?: RequestOptions) =>
  request<T>("PATCH", path, { ...options, body });
export const apiPut = <T>(path: string, body?: unknown, options?: RequestOptions) =>
  request<T>("PUT", path, { ...options, body });
export const apiDelete = <T>(path: string, options?: RequestOptions) => request<T>("DELETE", path, options);

/** A message for people, with the reference when there is one. */
export function errorText(error: unknown): string {
  if (error instanceof ApiError) {
    return error.reference && error.status >= 500
      ? `${error.message} Reference: ${error.reference}`
      : error.message;
  }
  return FALLBACK_MESSAGE;
}

/** Field errors from a validation_failed response, keyed by field name. */
export function fieldErrors(error: unknown): Record<string, string> {
  if (!(error instanceof ApiError) || error.code !== "validation_failed") return {};
  const fields = (error.details.fields ?? []) as { field: string; problem: string }[];
  const result: Record<string, string> = {};
  for (const item of fields) {
    const key = item.field.split(".").pop() ?? item.field;
    result[key] = item.problem;
  }
  return result;
}
