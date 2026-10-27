# syntax=docker/dockerfile:1
# The one Bullseye image: the media core, the control plane and the web app, under a small
# supervisor (deploy/supervisor.sh). The build stages run on the build machine's own architecture
# and cross-publish, so a second architecture needs no emulation; the final stage has no RUN for
# the same reason. Only linux/amd64 is built and published until the repository is public.
#
# The base images are pinned by exact tag and digest (the digest is of the multi-architecture
# index). Dependabot (.github/dependabot.yml) proposes new ones; to update by hand, read the
# digest with: docker buildx imagetools inspect mcr.microsoft.com/dotnet/sdk:<tag>

# The web app. Only web/ is needed: the design tokens' source under design-system/ is compared
# with web/'s copy by a unit test, which CI runs, not by the build.
FROM --platform=$BUILDPLATFORM node:24.21.0-bookworm-slim@sha256:d6aa754f16b3197301076f047b5def2f02ea1dbbc2ca920407d46d7ec7f87b20 AS web
WORKDIR /src/web
COPY web/package.json web/package-lock.json web/.npmrc ./
RUN npm ci --ignore-scripts
COPY web/ ./
# The type check and the production bundle, then the check that it holds no mock and no gallery.
RUN npm run build && npm run build:check

# Only the project files of src/, with their directories: lets the restore layer be cached until
# a project file or a package version changes, whatever projects the two hosts come to use.
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0.401@sha256:e70cdb7f80b0348f5cb85f19a8f670fca061f033d57eed12fa003d58b0e06317 AS manifests
COPY src/ /s/
RUN mkdir /m && cd /s && find . -name '*.csproj' -exec cp --parents '{}' /m ';'

FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0.401@sha256:e70cdb7f80b0348f5cb85f19a8f670fca061f033d57eed12fa003d58b0e06317 AS build
ARG TARGETARCH
WORKDIR /src
# Docker names the architectures amd64 and arm64; dotnet names them x64 and arm64.
RUN case "$TARGETARCH" in amd64) echo x64 ;; arm64) echo arm64 ;; *) echo "unsupported architecture: $TARGETARCH" >&2; exit 1 ;; esac > /arch
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY --from=manifests /m/ src/
RUN dotnet restore src/Bullseye.Media.Host/Bullseye.Media.Host.csproj --runtime "linux-$(cat /arch)" \
 && dotnet restore src/Bullseye.Control.Host/Bullseye.Control.Host.csproj --runtime "linux-$(cat /arch)"
COPY src/ src/
RUN dotnet publish src/Bullseye.Media.Host/Bullseye.Media.Host.csproj \
      --no-restore --configuration Release --runtime "linux-$(cat /arch)" --no-self-contained --output /out/media \
 && dotnet publish src/Bullseye.Control.Host/Bullseye.Control.Host.csproj \
      --no-restore --configuration Release --runtime "linux-$(cat /arch)" --no-self-contained --output /out/control
# Empty directories for the volumes, so that the final stage can copy them with an owner.
RUN mkdir -p /out/data /out/recordings
COPY deploy/supervisor.sh /out/supervisor.sh
RUN chmod 0755 /out/supervisor.sh

# FFmpeg for the stills of search (1c) and for the AI host (1d): BtbN/FFmpeg-Builds' LGPL build with shared libraries (not the
# static one), so that one copy serves both: the ffmpeg binary is on the PATH and the libraries are in /app/ffmpeg/lib, where the
# AI host links them. It is FFmpeg under the LGPL version 3 (the build is --enable-version3; it is not "2.1 or later"), built
# without --enable-gpl and --enable-nonfree. Only the binary, its libraries and the licence move on: no ffprobe, no ffplay, no
# headers. The ffmpeg binary needs every one of its libraries, so none is dropped.
#
# To update the pin: pick a newer month-end release of https://github.com/BtbN/FFmpeg-Builds/releases, change FFMPEG_RELEASE,
# FFMPEG_BUILD and FFMPEG_COMMIT, copy the two SHA-256 values of the lgpl-shared-9.0 files for linux64 and linuxarm64 from that
# release's checksums.sha256, build the image, rerun deploy/smoke.sh (it runs ffmpeg -version and looks for the licence files) and
# redo gate B8's timing. A hash that does not match fails the build.
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0.401@sha256:e70cdb7f80b0348f5cb85f19a8f670fca061f033d57eed12fa003d58b0e06317 AS ffmpeg
ARG TARGETARCH
ARG FFMPEG_RELEASE=autobuild-2026-09-30-13-08
ARG FFMPEG_BUILD=n9.0.2-17-g2a571b6068
ARG FFMPEG_COMMIT=2a571b6068
ARG FFMPEG_SHA256_AMD64=7a1ba2af36e5beeb98151e766a903b1d115f2206a86571f17f873cd7292c424f
ARG FFMPEG_SHA256_ARM64=1aa02c59afe06dea2602b40517a5cb75c0ff6d524f217b5aea1f0ca07977cd51
# The SDK image has no xz, which the tarball needs (a tool of this build stage only; apt checks the package's signature).
RUN apt-get update && apt-get install --no-install-recommends --yes xz-utils && rm -rf /var/lib/apt/lists/*
RUN <<'EOF'
set -eu
case "$TARGETARCH" in
  amd64) kind=linux64; sha="$FFMPEG_SHA256_AMD64" ;;
  arm64) kind=linuxarm64; sha="$FFMPEG_SHA256_ARM64" ;;
  *) echo "unsupported architecture: $TARGETARCH" >&2; exit 1 ;;
esac
file="ffmpeg-${FFMPEG_BUILD}-${kind}-lgpl-shared-9.0.tar.xz"
curl -fsSL -o /tmp/ffmpeg.tar.xz "https://github.com/BtbN/FFmpeg-Builds/releases/download/${FFMPEG_RELEASE}/${file}"
echo "${sha}  /tmp/ffmpeg.tar.xz" | sha256sum -c -
mkdir /x
tar -xJf /tmp/ffmpeg.tar.xz -C /x --strip-components=1
mkdir -p /out/ffmpeg/bin /out/licenses/ffmpeg
cp /x/bin/ffmpeg /out/ffmpeg/bin/ffmpeg
cp -a /x/lib /out/ffmpeg/lib
rm -rf /out/ffmpeg/lib/pkgconfig
cp /x/LICENSE.txt /out/licenses/ffmpeg/LICENSE.txt
# The notices of the third-party libraries BtbN bundles (BSD, Apache, MPL and other licences): every notice file the
# tarball carries beside the binary, and the list of libraries the configure line of the build enabled, read from the
# binary's text (it is not run here: the build stage may be another architecture).
for notice in /x/*.txt /x/*.md /x/licenses; do
  [ -e "$notice" ] && [ "$notice" != /x/LICENSE.txt ] && cp -a "$notice" /out/licenses/ffmpeg/ || true
done
{
  echo "Libraries enabled in this build's configure line (their licences are their own; see the files beside this one):"
  grep -a -o -- '--enable-[a-z0-9_-]*' /x/bin/ffmpeg | sort -u
  echo
  echo "Shared libraries shipped in /app/ffmpeg/lib:"
  ls /out/ffmpeg/lib
} > /out/licenses/ffmpeg/LIBRARIES.txt
cat > /out/licenses/ffmpeg/SOURCE.txt <<TXT
This is FFmpeg, under the GNU Lesser General Public License version 3 (see LICENSE.txt),
built without --enable-gpl and --enable-nonfree by the scripts of BtbN/FFmpeg-Builds.

Release:  https://github.com/BtbN/FFmpeg-Builds/releases/tag/${FFMPEG_RELEASE}
File:     ${file}
FFmpeg:   https://github.com/FFmpeg/FFmpeg/commit/${FFMPEG_COMMIT}  (${FFMPEG_BUILD})
Scripts:  https://github.com/BtbN/FFmpeg-Builds  (the release above was built by them; BtbN applies its own patches)
Notices:  LIBRARIES.txt lists the libraries the build bundles; any notice files the release carries are beside this file.

Only bin/ffmpeg, the shared libraries and the licence were taken from the file. They are
used as built; nothing was changed.
TXT
ls /x /out/ffmpeg/lib
EOF

# The ASP.NET runtime image, not a chiseled or globalization-invariant one: the account store
# normalises user names with ICU and refuses to start without it, so ICU stays in the image.
FROM mcr.microsoft.com/dotnet/aspnet:10.0.12@sha256:222759b391a1aaf241166672c8f99b2d4ada452e7b5319f3c6e8f265a37b5ad4 AS final
# The .NET images ship the unprivileged user "app" with this id.
ARG APP_UID=1654
# Both processes read the same data and key directories: the shared identity of their mutual-TLS
# link (the media core listens on 127.0.0.1:7443, the control plane dials it there), the media
# core's key with the configuration it saved, and the control plane's database and keys.
ENV DOTNET_gcServer=0 \
    DOTNET_TieredPGO=0 \
    DOTNET_EnableDiagnostics=0 \
    BULLSEYE_DATA=/data \
    BULLSEYE_KEY_DIR=/data/keys \
    BULLSEYE_RECORDINGS=/recordings \
    BULLSEYE_WEB_ROOT=/app/web
# The control host starts ffmpeg by this name (stills); the AI host finds the libraries in /app/ffmpeg/lib.
ENV PATH="/app/ffmpeg/bin:${PATH}"
COPY --from=build --chown=${APP_UID}:${APP_UID} /out/data /data
COPY --from=build --chown=${APP_UID}:${APP_UID} /out/recordings /recordings
COPY --from=build /out/media /app/media
COPY --from=build /out/control /app/control
COPY --from=web /src/web/dist /app/web
COPY --from=ffmpeg --chown=0:0 /out/ffmpeg /app/ffmpeg
COPY --from=ffmpeg --chown=0:0 /out/licenses /app/licenses
COPY --from=build /out/supervisor.sh /app/supervisor.sh
USER ${APP_UID}
WORKDIR /data
VOLUME ["/data", "/recordings"]
# 8443: HTTPS. 8080: a redirect to it, or the one port served behind a reverse proxy. The media
# core's 7443 is on the loopback only and is not exposed.
EXPOSE 8443 8080
# Healthy: the control plane answers GET api/v1/health/ready on the loopback, asked by its own
# executable (the image has no curl). A media core that is away does not make the box unhealthy:
# a restart would stop the recording too; the web app's health indicator says it instead.
# Each check starts a .NET process, so it runs every 2 minutes only (Docker only reports health);
# Task 38 times one on the smallest box. --start-interval (Docker 25 and later; older engines
# ignore it) checks every 5 s during the start period, so the first healthy answer does not wait.
HEALTHCHECK --interval=120s --timeout=10s --start-period=40s --start-interval=5s --retries=3 \
  CMD ["dotnet", "/app/control/Bullseye.Control.Host.dll", "--health"]
STOPSIGNAL SIGTERM
ENTRYPOINT ["/app/supervisor.sh"]
