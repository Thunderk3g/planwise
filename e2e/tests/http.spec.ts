import { expect, test } from "@playwright/test";

function nonceOf(csp: string | undefined): string | undefined {
  return /'nonce-([^']+)'/.exec(csp ?? "")?.[1];
}

test("pages get a fresh CSP nonce and the security headers", async ({ request }) => {
  const first = await request.get("/");
  const second = await request.get("/");
  const csp = first.headers()["content-security-policy"];
  const nonce = nonceOf(csp);
  expect(nonce).toBeTruthy();
  expect(nonceOf(second.headers()["content-security-policy"])).not.toBe(nonce);
  expect(csp).toContain("frame-ancestors 'none'");
  expect(csp).not.toContain("unsafe-eval");

  // Every script tag carries this request's nonce.
  const scripts = (await first.text()).match(/<script\b[^>]*>/g) ?? [];
  expect(scripts.length).toBeGreaterThan(0);
  for (const tag of scripts) expect(tag).toContain(`nonce="${nonce}"`);

  const headers = first.headers();
  expect(headers["strict-transport-security"]).toContain("max-age=31536000");
  expect(headers["x-frame-options"]).toBe("DENY");
  expect(headers["x-content-type-options"]).toBe("nosniff");
  expect(headers["referrer-policy"]).toBe("same-origin");
  expect(headers["x-robots-tag"]).toContain("noindex");
  expect(first.headersArray().filter((h) => h.name.toLowerCase() === "x-request-id")).toHaveLength(1);
});

test("API health and error format through the proxy", async ({ request }) => {
  const health = await request.get("/api/v1/health");
  expect(health.status()).toBe(200);
  expect(await health.json()).toEqual({ status: "ok" });
  expect(health.headers()["content-security-policy"]).toBe("default-src 'none'; frame-ancestors 'none'");
  expect(health.headers()["cache-control"]).toBe("no-store");

  // Without a session, every API route except the public ones answers 401.
  const missing = await request.get("/api/v1/no-such-thing");
  expect(missing.status()).toBe(401);
  const body = await missing.json();
  expect(body.error.code).toBe("unauthenticated");
  expect(body.error.request_id).toBe(missing.headers()["x-request-id"]);
});

test("the proxy refuses request bodies over 1 MB", async ({ request }) => {
  const response = await request.post("/api/v1/health", {
    data: Buffer.alloc(1_100_000, 120),
    headers: { "content-type": "application/octet-stream" },
  });
  expect(response.status()).toBe(413);
});

test("plain HTTP redirects to HTTPS, except the certificate trust page", async ({
  request,
  baseURL,
}) => {
  const host = new URL(baseURL!).host;
  const redirect = await request.get(`http://${host}/some/page`, { maxRedirects: 0 });
  expect(redirect.status()).toBe(308);
  // The redirect keeps a non-standard published HTTPS port (PLANWISE_HTTPS_PORT).
  const location = redirect.headers()["location"].replace(/^(https:\/\/[^/:]+):\d+/, "$1");
  expect(location).toBe(`https://${host}/some/page`);

  const trust = await request.get(`http://${host}/trust`, { maxRedirects: 0 });
  expect(trust.status()).toBe(200);
  expect(await trust.text()).toContain("Set up this device for Planwise");
});
