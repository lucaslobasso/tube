#!/bin/sh
# YouTube changes often; yt-dlp follows within days. Updating on every start means a container
# restart is usually all it takes to fix playback. Set TUNEBOX_UPDATE_YTDLP=0 to keep the
# version baked into the image.
if [ "${TUNEBOX_UPDATE_YTDLP:-1}" = "1" ]; then
  echo "Updating yt-dlp..."
  if ! timeout 120 /opt/ytdlp/bin/pip install --no-cache-dir --disable-pip-version-check -q -U "yt-dlp[default]"; then
    echo "yt-dlp update failed, keeping $(/opt/ytdlp/bin/yt-dlp --version)"
  fi
fi
exec /app/tunebox-server
