# syntax=docker/dockerfile:1

# Smart-X Gateway, multi-stage build.
#
# The API project references the Blazor WebAssembly client, so publishing the API also
# compiles the client into its wwwroot. One image holds the whole stack.

# ---- Build ------------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Project files first, then restore, so the restore layer stays cached until a .csproj
# changes. Directory.Build.props has to come with them because it holds the target
# framework and the shared ASP.NET Core version, and the restore fails without it.
COPY SmartX.slnx Directory.Build.props ./
COPY src/SmartX.Core/SmartX.Core.csproj      src/SmartX.Core/
COPY src/SmartX.Api/SmartX.Api.csproj        src/SmartX.Api/
COPY src/SmartX.Client/SmartX.Client.csproj  src/SmartX.Client/
COPY tests/Directory.Build.props             tests/
COPY tests/SmartX.Core.Tests/SmartX.Core.Tests.csproj tests/SmartX.Core.Tests/

RUN dotnet restore src/SmartX.Api/SmartX.Api.csproj

COPY . .

# No workload restore: a Blazor WebAssembly app that is not AOT-compiled does not need one.
RUN dotnet publish src/SmartX.Api/SmartX.Api.csproj \
        --configuration Release \
        --no-restore \
        --output /app/publish

# ---- Runtime ----------------------------------------------------------------
# The ASP.NET runtime image rather than the SDK, so no compilers or source ship with it.
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app

# curl is only here for the health check, which calls the gateway's own health endpoint.
RUN apt-get update \
    && apt-get install -y --no-install-recommends curl \
    && rm -rf /var/lib/apt/lists/*

COPY --from=build /app/publish .

# The data folder is created and handed to the non-root user before switching to it,
# otherwise the gateway could not write its key or any uploaded file.
RUN mkdir -p /app/data && chown -R $APP_UID:$APP_UID /app/data

USER $APP_UID

# Attachments and the generated key live here. compose.yaml mounts a volume over it.
VOLUME ["/app/data"]

HEALTHCHECK --interval=30s --timeout=5s --start-period=25s --retries=3 \
    CMD curl --fail --silent http://localhost:8080/api/gateway/health || exit 1

ENV ASPNETCORE_URLS=http://+:8080 \
    ASPNETCORE_ENVIRONMENT=Production \
    DOTNET_gcServer=1

EXPOSE 8080

ENTRYPOINT ["dotnet", "SmartX.Api.dll"]
