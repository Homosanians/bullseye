# syntax=docker/dockerfile:1
# Block 1e, Task 1: the audio spike's image (the check page, its sockets and the bench). Build machine only.
#   docker compose -p bullseye-dev -f tools/AudioSpike/compose.yaml build audiospike
# The same SDK and aspnet bases (digests) as the 1d spike, and the same checked BtbN FFmpeg 9.0 for the AAC row of V4.

FROM mcr.microsoft.com/dotnet/sdk:10.0.401@sha256:e70cdb7f80b0348f5cb85f19a8f670fca061f033d57eed12fa003d58b0e06317 AS build
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY tools/AudioSpike/ tools/AudioSpike/
RUN dotnet publish tools/AudioSpike/AudioSpike.csproj --configuration Release --runtime linux-x64 --no-self-contained --output /out/app

# BtbN's LGPL shared FFmpeg 9.0 (the release of 1c D21 and the 1d spike): the libraries and the ffmpeg binary.
FROM mcr.microsoft.com/dotnet/sdk:10.0.401@sha256:e70cdb7f80b0348f5cb85f19a8f670fca061f033d57eed12fa003d58b0e06317 AS ffmpeg
ARG FFMPEG_TAR=ffmpeg-n9.0.2-17-g2a571b6068-linux64-lgpl-shared-9.0.tar.xz
ARG FFMPEG_SHA256=7a1ba2af36e5beeb98151e766a903b1d115f2206a86571f17f873cd7292c424f
RUN curl -fsSL -o /tmp/xz-utils.deb "https://archive.ubuntu.com/ubuntu/pool/main/x/xz-utils/xz-utils_5.6.1%2Breally5.4.5-1ubuntu0.4_amd64.deb" \
 && echo "18ef3c30308990626cfbda8b6336ef6ef5a412d1991bdad0cdaa226fd2041ffe  /tmp/xz-utils.deb" | sha256sum -c - \
 && mkdir /xz && dpkg-deb -x /tmp/xz-utils.deb /xz \
 && curl -fsSL -o /tmp/ffmpeg.tar.xz "https://github.com/BtbN/FFmpeg-Builds/releases/download/autobuild-2026-09-30-13-08/${FFMPEG_TAR}" \
 && echo "${FFMPEG_SHA256}  /tmp/ffmpeg.tar.xz" | sha256sum -c - \
 && /xz/usr/bin/xz -dk /tmp/ffmpeg.tar.xz \
 && mkdir /x && tar -xf /tmp/ffmpeg.tar -C /x --strip-components=1 \
 && mkdir -p /out/ffmpeg/bin \
 && cp -a /x/lib /out/ffmpeg/lib && cp /x/bin/ffmpeg /out/ffmpeg/bin/ffmpeg

FROM mcr.microsoft.com/dotnet/aspnet:10.0.12@sha256:222759b391a1aaf241166672c8f99b2d4ada452e7b5319f3c6e8f265a37b5ad4 AS final
ARG APP_UID=1654
ENV DOTNET_gcServer=0 \
    DOTNET_TieredPGO=0 \
    DOTNET_EnableDiagnostics=0 \
    LD_LIBRARY_PATH=/app/ffmpeg/lib
COPY --from=build /out/app /app/audiospike
COPY --from=ffmpeg /out/ffmpeg /app/ffmpeg
USER ${APP_UID}
WORKDIR /work
ENTRYPOINT ["dotnet", "/app/audiospike/audiospike.dll"]
CMD ["bench", "--ffmpeg", "/app/ffmpeg/bin/ffmpeg"]
