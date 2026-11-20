# Station server + web client in one image. Audio comes from the yt-resolver sidecar
# (STATION_RESOLVER_URL, see compose.yaml), so the image needs no Python, yt-dlp or Deno.
# Build from the repo root:  docker build -f docker/Dockerfile -t station .
# Multi-arch: works for linux/amd64 and linux/arm64 (buildx sets TARGETARCH).

# ---- web client ----------------------------------------------------------------------------
FROM node:22-bookworm-slim AS web
WORKDIR /src/client
COPY client/package.json client/package-lock.json ./
RUN npm ci --no-fund --no-audit
COPY client/ ./
RUN npm run build

# ---- server (Native AOT) ---------------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/sdk:11.0 AS server
ARG TARGETARCH
RUN apt-get update && apt-get install -y --no-install-recommends clang zlib1g-dev && rm -rf /var/lib/apt/lists/*
WORKDIR /src/server
COPY server/ ./
RUN case "${TARGETARCH:-amd64}" in arm64) RID=linux-arm64 ;; *) RID=linux-x64 ;; esac \
 && dotnet publish Station.Server -c Release -r "$RID" -o /out --nologo \
 && rm -f /out/*.pdb /out/*.dbg /out/*.staticwebassets.*.json

# ---- runtime ---------------------------------------------------------------------------------
# runtime-deps (Ubuntu): same distro as the sdk:11.0 build stage (glibc must match), with the native
# libraries and CA certificates an AOT binary needs. Runs as its built-in non-root user "app".
FROM mcr.microsoft.com/dotnet/runtime-deps:11.0
COPY --from=server /out/station-server /app/station-server
COPY --from=web /src/client/dist /app/web
RUN chmod +x /app/station-server

ENV STATION_PORT=7336 \
    STATION_WEB=/app/web
USER app
EXPOSE 7336
ENTRYPOINT ["/app/station-server"]
