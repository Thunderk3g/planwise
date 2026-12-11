# syntax=docker/dockerfile:1
# Planwise API image (ASP.NET Core). The same image runs every backend process:
#   dotnet TaskHub.Api.dll                 the API on :8000
#   dotnet TaskHub.Api.dll migrate         SQL migrations, then exits
#   dotnet TaskHub.Api.dll worker          background jobs
#   dotnet TaskHub.Api.dll cli <command>   admin commands
ARG SDK_IMAGE=mcr.microsoft.com/dotnet/sdk:10.0
ARG RUNTIME_IMAGE=mcr.microsoft.com/dotnet/aspnet:10.0

FROM ${SDK_IMAGE} AS build
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
WORKDIR /src
# Restore first so package downloads are cached between code changes.
COPY global.json Directory.Build.props Directory.Packages.props TaskHub.slnx ./
COPY src/TaskHub.Api/TaskHub.Api.csproj src/TaskHub.Api/
COPY tests/TaskHub.Tests/TaskHub.Tests.csproj tests/TaskHub.Tests/
RUN dotnet restore TaskHub.slnx
COPY src ./src
COPY tests ./tests
RUN dotnet publish src/TaskHub.Api/TaskHub.Api.csproj -c Release --no-restore -o /app

# Test image: the SDK plus the source (used by CI and `docker compose run api-test`).
FROM build AS test
RUN dotnet build tests/TaskHub.Tests/TaskHub.Tests.csproj -c Release --no-restore
CMD ["dotnet", "test", "--project", "tests/TaskHub.Tests/TaskHub.Tests.csproj", "-c", "Release", "--no-build"]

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
WORKDIR /app
COPY --from=build /app ./
ARG PLANWISE_VERSION=dev
ENV PLANWISE_VERSION=${PLANWISE_VERSION}
USER 10001:10001
EXPOSE 8000
ENTRYPOINT ["dotnet", "TaskHub.Api.dll"]
CMD ["api"]
