/**
 * Content-Security-Policy for pages (architecture.md 4.6).
 * Scripts need the per-request nonce; nothing may load from another origin.
 */
export function buildCsp(nonce: string, isDev: boolean, plainHttp = false): string {
  const directives = [
    "default-src 'self'",
    `script-src 'self' 'nonce-${nonce}' 'strict-dynamic'${isDev ? " 'unsafe-eval'" : ""}`,
    // Style attributes (used by UI libraries) cannot carry a nonce.
    "style-src 'self' 'unsafe-inline'",
    "img-src 'self' data:",
    "font-src 'self'",
    // Meeting recordings are played from this server only.
    "media-src 'self'",
    `connect-src 'self'${isDev ? " ws:" : ""}`,
    "frame-ancestors 'none'",
    "base-uri 'none'",
    "form-action 'self'",
    "object-src 'none'",
    // Not in plain-HTTP mode (CADDY_TLS=off): there is no HTTPS to upgrade to, and the
    // browser would fail to load every script and stylesheet.
    ...(isDev || plainHttp ? [] : ["upgrade-insecure-requests"]),
  ];
  return directives.join("; ");
}
