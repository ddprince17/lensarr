# syntax=docker/dockerfile:1
FROM --platform=$BUILDPLATFORM node:24-bookworm-slim AS frontend
WORKDIR /build/Frontend
COPY src/DavidHome.MediaLibrary.Reporting/Frontend/package*.json ./
RUN npm ci --no-audit --no-fund
COPY src/DavidHome.MediaLibrary.Reporting/Frontend/ ./
RUN npm run build

FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG VERSION=0.0.0-local
ARG REVISION=local
WORKDIR /build
COPY global.json DavidHome.MediaLibrary.Reporting.sln ./
COPY src/ ./src/
COPY --from=frontend /build/wwwroot/dist/ ./src/DavidHome.MediaLibrary.Reporting/wwwroot/dist/
RUN dotnet restore src/DavidHome.MediaLibrary.Reporting/DavidHome.MediaLibrary.Reporting.csproj --locked-mode
RUN dotnet publish src/DavidHome.MediaLibrary.Reporting/DavidHome.MediaLibrary.Reporting.csproj --no-restore -c Release -o /publish -p:UseAppHost=false -p:Version="$VERSION" -p:SourceRevisionId="$REVISION"

FROM --platform=linux/amd64 mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /publish/ ./
USER root
RUN mkdir -p /data && chown $APP_UID:$APP_UID /data && chmod 700 /data
ENV ASPNETCORE_HTTP_PORTS=8080 \
    Reporting__DataPath=/data \
    DOTNET_EnableDiagnostics=0
USER $APP_UID
EXPOSE 8080
VOLUME ["/data"]
ENTRYPOINT ["dotnet", "DavidHome.MediaLibrary.Reporting.dll"]
