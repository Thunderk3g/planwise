// Container healthcheck for the web service (docker-compose.yml). Not proxied publicly
// in any special way; it only says the Next.js server is answering.
export function GET() {
  return new Response("ok", { headers: { "content-type": "text/plain", "cache-control": "no-store" } });
}
