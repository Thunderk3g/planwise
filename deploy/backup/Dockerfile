# syntax=docker/dockerfile:1
# Backup image: built FROM the same Postgres image as the database, so pg_dump and
# pg_restore always match the server's major version (B6). Build context: ./deploy
FROM postgres:19.0-trixie@sha256:4ea94de574c17f0372722806c949757050fbb1cd7648410fe45d6bba275cc00e
RUN apt-get update \
 && apt-get install -y --no-install-recommends age zstd jq gh curl ca-certificates openssl \
 && rm -rf /var/lib/apt/lists/*
COPY postgres/roles.sql postgres/database.sql /usr/local/share/taskhub/
COPY backup/bin/taskhub-backup /usr/local/bin/taskhub-backup
COPY backup/lib/ /usr/local/lib/taskhub-backup/
# Runs as UID 10003, the same service account as Caddy, so it can read Caddy's private CA
# folder (mode 0700) and back it up (architecture.md 9.2). initdb needs a passwd entry.
RUN chmod 0755 /usr/local/bin/taskhub-backup \
 && groupadd --gid 10003 taskhub-backup \
 && useradd --uid 10003 --gid 10003 --home-dir /backups --no-create-home --shell /usr/sbin/nologin taskhub-backup \
 && mkdir -p /backups \
 && chown 10003:10003 /backups
ENV GH_CONFIG_DIR=/tmp/gh \
    GH_NO_UPDATE_NOTIFIER=1 \
    GH_PROMPT_DISABLED=1
USER 10003:10003
ENTRYPOINT ["taskhub-backup"]
CMD ["daemon"]
