# Tube server + web client in one image. Audio comes from the yt-resolver sidecar
# (TUBE_RESOLVER_URL, see compose.yaml), so the image needs no Python, yt-dlp or Deno.
# Build from the repo root:  docker build -f docker/Dockerfile -t tube .
# Multi-arch: works for linux/amd64 and linux/arm64 (buildx sets TARGETARCH).

# ---- web client ----------------------------------------------------------------------------
FROM node:22-bookworm-slim AS web
WORKDIR /src/client
COPY client/package.json client/package-lock.json ./
RUN npm ci --no-fund --no-audit
COPY client/ ./
# transit:verify also checks the vendored Windows app icons
COPY windows/Tube.Windows/*.ico windows/Tube.Windows/*.png /src/windows/Tube.Windows/
# transit:verify also checks the vendored PIN gate server file
COPY server/Tube.Server/Transit/ /src/server/Tube.Server/Transit/
RUN npm run transit:verify && npm run build && npm run build:tizen

# ---- server (Native AOT) ---------------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/sdk:11.0 AS server
ARG TARGETARCH
RUN apt-get update && apt-get install -y --no-install-recommends clang zlib1g-dev && rm -rf /var/lib/apt/lists/*
WORKDIR /src/server
COPY server/ ./
RUN case "${TARGETARCH:-amd64}" in arm64) RID=linux-arm64 ;; *) RID=linux-x64 ;; esac \
 && dotnet publish Tube.Server -c Release -r "$RID" -o /out --nologo \
 && rm -f /out/*.pdb /out/*.dbg /out/*.staticwebassets.*.json

# ---- runtime ---------------------------------------------------------------------------------
# runtime-deps (Ubuntu): same distro as the sdk:11.0 build stage (glibc must match), with the native
# libraries and CA certificates an AOT binary needs. Runs as its built-in non-root user "app".
FROM mcr.microsoft.com/dotnet/runtime-deps:11.0
LABEL org.opencontainers.image.source="https://github.com/lucaslobasso/tube"
LABEL org.opencontainers.image.description="Tube: a YouTube Music player for Samsung TVs, browsers and Windows"
LABEL org.opencontainers.image.licenses="MIT"
COPY --from=server /out/tube-server /app/tube-server
COPY --from=web /src/client/dist /app/web
# The TV app's in-app update bundle (manifest.json, app.js, app.css), served at /tv/ (TUBE_WEB=/app/web).
COPY --from=web /src/client/dist-tizen/tv /app/web/tv
RUN chmod +x /app/tube-server && mkdir -p /data /transit && chown app /data /transit

# The Google sign-in (refresh token) is kept in TUBE_DATA; mount a volume there.
ENV TUBE_PORT=7336 \
    TUBE_WEB=/app/web \
    TUBE_DATA=/data
# PIN gate (transit-ui 0.5.0): shared users.json; mount a volume at /transit, set TRANSIT_SECRET to turn it on.
# Add a user (the PIN is read from stdin): docker exec -i tube /app/tube-server --transit-set-pin <name>
ENV TRANSIT_USERS=/transit/users.json
USER app
EXPOSE 7336
ENTRYPOINT ["/app/tube-server"]
