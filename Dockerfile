# MusicSync home server: the PC server with spotDL, yt-dlp and FFmpeg inside, all data in /data.
# Build:  docker build -t musicsync-server .
# Run:    see deploy/docker/docker-compose.yml

ARG DOTNET_VERSION=10.0

# --- build -------------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/sdk:${DOTNET_VERSION} AS build
WORKDIR /src
# Only the server and the shared library; the phone, tray and installer projects are not needed.
COPY Directory.Build.props ./
COPY src/MusicSync.Shared/MusicSync.Shared.csproj src/MusicSync.Shared/
COPY src/MusicSync.PcServer/MusicSync.PcServer.csproj src/MusicSync.PcServer/
RUN dotnet restore src/MusicSync.PcServer/MusicSync.PcServer.csproj
COPY src/MusicSync.Shared/ src/MusicSync.Shared/
COPY src/MusicSync.PcServer/ src/MusicSync.PcServer/
ARG VERSION=0.0.0
RUN dotnet publish src/MusicSync.PcServer/MusicSync.PcServer.csproj \
        --configuration Release --no-restore --output /app \
        -p:Version=${VERSION} -p:UseAppHost=false

# --- runtime -----------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/aspnet:${DOTNET_VERSION} AS runtime

# Pinned tool versions; a new image is how the tools are updated (automatic updates are off on Linux).
ARG SPOTDL_VERSION=4.6.0
ARG YTDLP_VERSION=2026.12.12

RUN apt-get update \
    && apt-get install -y --no-install-recommends ffmpeg python3 python3-venv \
    && rm -rf /var/lib/apt/lists/* \
    && python3 -m venv /opt/tools \
    && /opt/tools/bin/pip install --no-cache-dir "spotdl==${SPOTDL_VERSION}" "yt-dlp==${YTDLP_VERSION}" \
    && /opt/tools/bin/spotdl --version && /opt/tools/bin/yt-dlp --version && ffmpeg -version | head -n 1

COPY --from=build /app /app
COPY deploy/docker/entrypoint.sh deploy/docker/healthcheck.py /usr/local/lib/musicsync/

# The image's non-root user "app"; /data is its volume (settings, paired phones, admin password, downloads).
# The scripts may have Windows line endings in a Windows checkout; sh needs LF.
RUN sed -i "s/\r$//" /usr/local/lib/musicsync/entrypoint.sh /usr/local/lib/musicsync/healthcheck.py \
    && chmod 0755 /usr/local/lib/musicsync/entrypoint.sh \
    && mkdir -p /data && chown app:app /data

ENV PATH="/opt/tools/bin:${PATH}" \
    MUSICSYNC_DATA_DIR=/data \
    MUSICSYNC_PORT=5222 \
    # The tools are pinned above and /opt/tools belongs to root: no self-update inside the container.
    Tools__AutoUpdate__Enabled=false \
    # The base image's default port 8080 is not used; MUSICSYNC_PORT sets the listen address.
    ASPNETCORE_HTTP_PORTS= \
    DOTNET_NOLOGO=1 \
    ASPNETCORE_ENVIRONMENT=Production \
    HOME=/data

USER app
WORKDIR /app
VOLUME ["/data"]
# HTTP for the phones and the web configuration; UDP for LAN discovery (with network_mode: host).
EXPOSE 5222/tcp 5223/udp

HEALTHCHECK --interval=30s --timeout=5s --start-period=30s --retries=3 \
    CMD ["python3", "/usr/local/lib/musicsync/healthcheck.py"]

ENTRYPOINT ["/usr/local/lib/musicsync/entrypoint.sh"]
CMD ["dotnet", "/app/MusicSync.PcServer.dll"]
