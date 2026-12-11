# syntax=docker/dockerfile:1
# Caddy with Planwise's config baked in, running as a non-root user.
FROM caddy:2.11.9-alpine@sha256:003a97808e781aa9f7e75cc2f43d34d461099031faf5e20faefb9f61126836f0
RUN addgroup -S -g 10003 caddy \
 && adduser -S -D -H -u 10003 -G caddy caddy \
 && mkdir -p /data/caddy /config/caddy \
 && chown -R caddy:caddy /data /config
COPY Caddyfile Caddyfile.http common.caddy /etc/caddy/
COPY srv /srv
# Syntax check at build time (adapt only; does not create certificates).
RUN PLANWISE_DOMAIN=localhost CADDY_TLS=internal caddy adapt --config /etc/caddy/Caddyfile >/dev/null \
 && PLANWISE_DOMAIN=localhost caddy adapt --config /etc/caddy/Caddyfile.http >/dev/null
USER caddy
# CADDY_TLS=off serves plain HTTP only (Caddyfile.http); anything else serves HTTPS.
CMD ["/bin/sh", "-c", "if [ \"$CADDY_TLS\" = off ]; then conf=/etc/caddy/Caddyfile.http; else conf=/etc/caddy/Caddyfile; fi; exec caddy run --config \"$conf\" --adapter caddyfile"]
