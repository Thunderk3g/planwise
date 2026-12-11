import { NextResponse, type NextRequest } from "next/server";

import { buildCsp } from "@/lib/csp";

// The second name is used in plain-HTTP mode (CADDY_TLS=off), where __Host- cookies are refused.
const SESSION_COOKIES = ["__Host-planwise_session", "planwise_session"];
// Read at request time from the container's environment (docker-compose.yml).
const PLAIN_HTTP = process.env["CADDY_TLS"]?.trim().toLowerCase() === "off";
// Pages that work without signing in.
const PUBLIC_PAGES = ["/login", "/accept", "/reset"];

function isPublic(pathname: string) {
  return PUBLIC_PAGES.some((page) => pathname === page || pathname.startsWith(`${page}/`));
}

/**
 * 1. Gives every page a fresh CSP nonce; Next.js applies it to its own scripts.
 * 2. Sends people without a session cookie to the sign-in page. It only checks that the
 *    cookie exists; the API decides whether the session is valid (architecture.md 3.4).
 */
export function proxy(request: NextRequest) {
  const { pathname, search } = request.nextUrl;
  if (!isPublic(pathname) && !SESSION_COOKIES.some((name) => request.cookies.has(name))) {
    const url = request.nextUrl.clone();
    url.pathname = "/login";
    url.search = pathname === "/" ? "" : `?next=${encodeURIComponent(pathname + search)}`;
    return NextResponse.redirect(url);
  }

  const nonce = Buffer.from(crypto.randomUUID()).toString("base64");
  const csp = buildCsp(nonce, process.env.NODE_ENV === "development", PLAIN_HTTP);

  const requestHeaders = new Headers(request.headers);
  requestHeaders.set("x-nonce", nonce);
  requestHeaders.set("Content-Security-Policy", csp);

  const response = NextResponse.next({ request: { headers: requestHeaders } });
  response.headers.set("Content-Security-Policy", csp);
  return response;
}

export const config = {
  matcher: [
    {
      source: "/((?!api|_next/static|_next/image|favicon.ico|healthz|robots.txt|brand/).*)",
      missing: [
        { type: "header", key: "next-router-prefetch" },
        { type: "header", key: "purpose", value: "prefetch" },
      ],
    },
  ],
};
