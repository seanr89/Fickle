# Stage 1: Build the React/TypeScript Admin SPA into src/FlagService.Api/wwwroot
FROM node:24-alpine AS web-build
WORKDIR /src/src/web

COPY src/web/package.json src/web/package-lock.json ./
RUN npm ci

COPY src/web/ ./
RUN npm run build

# Stage 2: Publish the .NET 10 API (with compiled SPA) and build the EF Core migrations bundle
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS dotnet-build
WORKDIR /src

# Copy solution, tool manifest, and project files first for Docker layer caching
COPY Directory.Build.props Fickle.sln ./
COPY .config/dotnet-tools.json ./.config/dotnet-tools.json
COPY src/FlagService.Api/FlagService.Api.csproj ./src/FlagService.Api/FlagService.Api.csproj
COPY src/FlagService.Sdk/FlagService.Sdk.csproj ./src/FlagService.Sdk/FlagService.Sdk.csproj
COPY tests/FlagService.UnitTests/FlagService.UnitTests.csproj ./tests/FlagService.UnitTests/FlagService.UnitTests.csproj
COPY tests/FlagService.IntegrationTests/FlagService.IntegrationTests.csproj ./tests/FlagService.IntegrationTests/FlagService.IntegrationTests.csproj

RUN dotnet restore src/FlagService.Api/FlagService.Api.csproj \
    && dotnet tool restore

COPY src/ ./src/
COPY --from=web-build /src/src/FlagService.Api/wwwroot ./src/FlagService.Api/wwwroot

RUN dotnet publish src/FlagService.Api/FlagService.Api.csproj \
        -c Release \
        -o /app/publish \
        --no-restore \
    && dotnet tool run dotnet-ef -- migrations bundle \
        --project src/FlagService.Api \
        --configuration Release \
        --output /app/efbundle \
        --force \
        --no-build \
    && chmod 755 /app/efbundle

# Stage 3: Minimal non-root ASP.NET Core 10 runtime image
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime

RUN apt-get update \
    && apt-get install -y --no-install-recommends curl \
    && rm -rf /var/lib/apt/lists/*

WORKDIR /app

COPY --from=dotnet-build --chown=$APP_UID:$APP_UID /app/publish ./
COPY --from=dotnet-build --chown=$APP_UID:$APP_UID /app/efbundle ./efbundle

ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080

USER $APP_UID

HEALTHCHECK --interval=15s --timeout=5s --start-period=10s --retries=3 \
    CMD curl -fsS http://127.0.0.1:8080/health/live || exit 1

ENTRYPOINT ["dotnet", "FlagService.Api.dll"]
