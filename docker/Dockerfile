# Tunebox server + web client in one image.
# Build from the repo root:  docker build -f docker/Dockerfile -t tunebox .

# ---- web client ----------------------------------------------------------------------------
FROM node:22-bookworm-slim AS web
WORKDIR /src/client
COPY client/package.json client/package-lock.json ./
RUN npm ci --no-fund --no-audit
COPY client/ ./
RUN npm run build

# ---- server (Native AOT) ---------------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/sdk:11.0 AS server
RUN apt-get update && apt-get install -y --no-install-recommends clang zlib1g-dev && rm -rf /var/lib/apt/lists/*
WORKDIR /src/server
COPY server/ ./
RUN dotnet publish Tunebox.Server -c Release -r linux-x64 -o /out --nologo \
 && rm -f /out/*.pdb /out/*.dbg /out/*.staticwebassets.*.json

# ---- deno (JavaScript runtime yt-dlp uses for YouTube's player challenges) -----------------
FROM debian:bookworm-slim AS deno
ARG DENO_VERSION=2.9.7
ADD https://github.com/denoland/deno/releases/download/v${DENO_VERSION}/deno-x86_64-unknown-linux-gnu.zip /tmp/deno.zip
RUN apt-get update && apt-get install -y --no-install-recommends unzip && unzip /tmp/deno.zip -d /out && chmod +x /out/deno

# ---- runtime ---------------------------------------------------------------------------------
# Python slim: yt-dlp runs as a Python package (no per-call unpacking like the standalone build),
# and the image already has the OpenSSL and CA certificates the server needs.
FROM python:3.13-slim-bookworm
ARG YTDLP_VERSION=2026.10.26
RUN useradd --create-home --uid 1000 tunebox \
 && python -m venv /opt/ytdlp \
 && /opt/ytdlp/bin/pip install --no-cache-dir "yt-dlp[default]==${YTDLP_VERSION}" \
 && chown -R tunebox:tunebox /opt/ytdlp
COPY --from=deno /out/deno /usr/local/bin/deno
COPY --from=server /out/tunebox-server /app/tunebox-server
COPY --from=web /src/client/dist /app/web
COPY docker/entrypoint.sh /app/entrypoint.sh
RUN chmod +x /app/entrypoint.sh /app/tunebox-server

ENV TUNEBOX_PORT=7336 \
    TUNEBOX_WEB=/app/web \
    TUNEBOX_YTDLP=/opt/ytdlp/bin/yt-dlp \
    TUNEBOX_UPDATE_YTDLP=1 \
    PATH=/opt/ytdlp/bin:$PATH
USER tunebox
EXPOSE 7336
ENTRYPOINT ["/app/entrypoint.sh"]
