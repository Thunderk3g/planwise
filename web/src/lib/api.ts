/**
 * Browser-side API client. All data comes from /api/v1 on the same origin
 * (architecture.md 3.4). Errors follow the API's single error format.
 */
export class ApiError extends Error {
  constructor(
    readonly code: string,
    message: string,
    readonly status: number,
    readonly requestId: string | null,
  ) {
    super(message);
    this.name = "ApiError";
  }
}

const FALLBACK_MESSAGE = "TaskHub is having trouble right now. Try again in a minute.";

async function toApiError(response: Response): Promise<ApiError> {
  const requestId = response.headers.get("x-request-id");
  try {
    const body = (await response.json()) as {
      error?: { code?: string; message?: string; request_id?: string | null };
    };
    if (body.error?.code && body.error.message) {
      return new ApiError(
        body.error.code,
        body.error.message,
        response.status,
        body.error.request_id ?? requestId,
      );
    }
  } catch {
    // Not JSON: Caddy's "restarting" page or a network error page.
  }
  return new ApiError("unavailable", FALLBACK_MESSAGE, response.status, requestId);
}

export async function apiGet<T>(path: string, init?: RequestInit): Promise<T> {
  let response: Response;
  try {
    response = await fetch(`/api/v1${path}`, {
      credentials: "same-origin",
      headers: { Accept: "application/json" },
      ...init,
    });
  } catch {
    throw new ApiError("network", FALLBACK_MESSAGE, 0, null);
  }
  if (!response.ok) {
    throw await toApiError(response);
  }
  return (await response.json()) as T;
}
