# syntax=docker/dockerfile:1
# Planwise API image (ASP.NET Core). The same image runs every backend process:
#   dotnet Planwise.Api.dll                 the API on :8000
#   dotnet Planwise.Api.dll migrate         SQL migrations, then exits
#   dotnet Planwise.Api.dll worker          background jobs
#   dotnet Planwise.Api.dll cli <command>   admin commands
ARG SDK_IMAGE=mcr.microsoft.com/dotnet/sdk:10.0
ARG RUNTIME_IMAGE=mcr.microsoft.com/dotnet/aspnet:10.0
# Only used to fetch ffmpeg (below); nothing of Python ends up in the final image.
ARG FFMPEG_IMAGE=python:3.12.16-slim-trixie@sha256:5b5fe805d367f8f5a359ded6ab2652b7f9a206453ee6ee789c0045ba6ec15016

# ffmpeg, for the optional Meetings and AI feature (docs/meetings.md): the build carried by
# the imageio-ffmpeg wheel, pinned and checked by hash in ffmpeg-requirements.txt.
FROM ${FFMPEG_IMAGE} AS ffmpeg
COPY ffmpeg-requirements.txt /tmp/ffmpeg-requirements.txt
RUN pip install --no-cache-dir --no-deps --require-hashes --target /opt/imageio -r /tmp/ffmpeg-requirements.txt \
 && install -m 0755 /opt/imageio/imageio_ffmpeg/binaries/ffmpeg-linux-* /usr/local/bin/ffmpeg \
 && /usr/local/bin/ffmpeg -hide_banner -version > /dev/null

FROM ${SDK_IMAGE} AS build
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
WORKDIR /src
# Restore first so package downloads are cached between code changes.
COPY global.json Directory.Build.props Directory.Packages.props Planwise.slnx ./
COPY src/Planwise.Api/Planwise.Api.csproj src/Planwise.Api/
COPY tests/Planwise.Tests/Planwise.Tests.csproj tests/Planwise.Tests/
RUN dotnet restore Planwise.slnx
COPY src ./src
COPY tests ./tests
RUN dotnet publish src/Planwise.Api/Planwise.Api.csproj -c Release --no-restore -o /app

# Test image: the SDK plus the source (used by CI and `docker compose run api-test`).
FROM build AS test
COPY --from=ffmpeg /usr/local/bin/ffmpeg /usr/local/bin/ffmpeg
RUN dotnet build tests/Planwise.Tests/Planwise.Tests.csproj -c Release --no-restore
CMD ["dotnet", "test", "--project", "tests/Planwise.Tests/Planwise.Tests.csproj", "-c", "Release", "--no-build"]

FROM ${RUNTIME_IMAGE} AS runtime
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    DOTNET_gcServer=0 \
    DOTNET_EnableDiagnostics=0 \
    ASPNETCORE_HTTP_PORTS=
# A new volume takes its owner from the folder it is mounted on, so uploads and meeting
# recordings work on a fresh install.
RUN groupadd --gid 10001 planwise \
 && useradd --uid 10001 --gid planwise --no-create-home --shell /usr/sbin/nologin planwise \
 && mkdir -p /data/attachments /data/meetings \
 && chown 10001:10001 /data/attachments /data/meetings
# Meeting recordings are converted with ffmpeg (IMAGEIO_FFMPEG_EXE names another binary).
COPY --from=ffmpeg /usr/local/bin/ffmpeg /usr/local/bin/ffmpeg
WORKDIR /app
COPY --from=build /app ./
ARG PLANWISE_VERSION=dev
ENV PLANWISE_VERSION=${PLANWISE_VERSION}
USER 10001:10001
EXPOSE 8000
ENTRYPOINT ["dotnet", "Planwise.Api.dll"]
CMD ["api"]
