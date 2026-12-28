# syntax=docker/dockerfile:1
FROM --platform=$BUILDPLATFORM node:26-bookworm-slim AS frontend
WORKDIR /build/Frontend
COPY src/DavidHome.Lensarr/Frontend/package*.json ./
RUN npm ci --no-audit --no-fund
COPY src/DavidHome.Lensarr/Frontend/ ./
RUN npm run build

FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:11.0 AS build
ARG VERSION=0.0.0-local
ARG REVISION=local
WORKDIR /build
COPY global.json DavidHome.Lensarr.sln ./
COPY src/ ./src/
COPY --from=frontend /build/wwwroot/dist/ ./src/DavidHome.Lensarr/wwwroot/dist/
RUN dotnet restore src/DavidHome.Lensarr/DavidHome.Lensarr.csproj --locked-mode
RUN dotnet publish src/DavidHome.Lensarr/DavidHome.Lensarr.csproj --no-restore -c Release -o /publish -p:UseAppHost=false -p:Version="$VERSION" -p:SourceRevisionId="$REVISION"

FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS runtime
ARG VERSION=0.0.0-local
ARG REVISION=local
LABEL org.opencontainers.image.title="Lensarr" \
      org.opencontainers.image.description="Self-hosted viewing reports and reviewed library cleanup for Plex and Jellyfin." \
      org.opencontainers.image.licenses="MIT" \
      org.opencontainers.image.version="$VERSION" \
      org.opencontainers.image.revision="$REVISION"
WORKDIR /app
COPY --from=build /publish/ ./
COPY LICENSE ./
USER root
RUN mkdir -p /data && chown $APP_UID:$APP_UID /data && chmod 700 /data
ENV ASPNETCORE_HTTP_PORTS=8080 \
    Reporting__DataPath=/data \
    DOTNET_EnableDiagnostics=0
USER $APP_UID
EXPOSE 8080
VOLUME ["/data"]
ENTRYPOINT ["dotnet", "DavidHome.Lensarr.dll"]
