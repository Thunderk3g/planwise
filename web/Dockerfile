# syntax=docker/dockerfile:1
ARG NODE_IMAGE=node:24.23.0-trixie-slim@sha256:83079001d4ca6bf276035aa1c7b819b9542fc87a858a4fdc52ccc014bbf92143

FROM ${NODE_IMAGE} AS deps
WORKDIR /app
ENV NEXT_TELEMETRY_DISABLED=1 npm_config_update_notifier=false npm_config_fund=false
COPY package.json package-lock.json ./
RUN npm ci --no-audit

FROM deps AS build
COPY . .
RUN npm run build

FROM ${NODE_IMAGE} AS runtime
ENV NODE_ENV=production \
    NEXT_TELEMETRY_DISABLED=1 \
    PORT=3000 \
    HOSTNAME=0.0.0.0
RUN groupadd --gid 10002 web \
 && useradd --uid 10002 --gid web --no-create-home --shell /usr/sbin/nologin web
WORKDIR /app
COPY --from=build --chown=10002:10002 /app/.next/standalone ./
COPY --from=build --chown=10002:10002 /app/.next/static ./.next/static
COPY --from=build --chown=10002:10002 /app/public ./public
USER 10002:10002
EXPOSE 3000
CMD ["node", "server.js"]
