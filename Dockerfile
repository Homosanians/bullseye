# syntax=docker/dockerfile:1
# The one Bullseye image: the media core, the control plane, the AI host with its models and the web app, under a small
# supervisor (deploy/supervisor.sh). The build stages run on the build machine's own architecture
# and cross-publish, so a second architecture needs no emulation; the final stage has no RUN for
# the same reason. Only linux/amd64 is built and published until the repository is public.
#
# The base images are pinned by exact tag and digest (the digest is of the multi-architecture
# index). Dependabot (.github/dependabot.yml) proposes new ones; to update by hand, read the
# digest with: docker buildx imagetools inspect mcr.microsoft.com/dotnet/sdk:<tag>

# The web app. Only web/ is needed: the design tokens' source under design-system/ is compared
# with web/'s copy by a unit test, which CI runs, not by the build.
FROM --platform=$BUILDPLATFORM node:26.12.1-bookworm-slim@sha256:88e480776c6149ff1d098cd304f44bf18057fb5d284a3329b78162d29821e28c AS web
WORKDIR /src/web
COPY web/package.json web/package-lock.json web/.npmrc ./
RUN npm ci --ignore-scripts
COPY web/ ./
# Where the source of this build is published, for the "Source code" link (AGPL section 13). Empty: the
# project's repository. A fork that runs a modified server sets it to its own (CONTRIBUTING.md).
ARG BULLSEYE_SOURCE_URL=
# The type check and the production bundle, then the check that it holds no mock and no gallery.
RUN VITE_SOURCE_URL="$BULLSEYE_SOURCE_URL" npm run build && npm run build:check

# Only the project files of src/, with their directories: lets the restore layer be cached until
# a project file or a package version changes, whatever projects the two hosts come to use.
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0.403@sha256:de4fe90a98845d75910b9769662465c84de1a934665c431279d1382b2bddc02b AS manifests
COPY src/ /s/
RUN mkdir /m && cd /s && find . -name '*.csproj' -exec cp --parents '{}' /m ';'

FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0.403@sha256:de4fe90a98845d75910b9769662465c84de1a934665c431279d1382b2bddc02b AS build
ARG TARGETARCH
# true for the end-to-end test's image only (--build-arg BULLSEYE_E2E=true): the AI host is then built with the colorblob
# fake family (Bullseye.Ai.Testing) and the image seeds its entry. The release image never holds either.
ARG BULLSEYE_E2E=false
WORKDIR /src
# Docker names the architectures amd64 and arm64; dotnet names them x64 and arm64.
RUN case "$TARGETARCH" in amd64) echo x64 ;; arm64) echo arm64 ;; *) echo "unsupported architecture: $TARGETARCH" >&2; exit 1 ;; esac > /arch
RUN case "$BULLSEYE_E2E" in true | false) ;; *) echo "BULLSEYE_E2E must be true or false, not '$BULLSEYE_E2E'" >&2; exit 1 ;; esac
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY --from=manifests /m/ src/
# The AI host's restore takes BULLSEYE_E2E too: the property decides whether it references Bullseye.Ai.Testing.
RUN dotnet restore src/Bullseye.Media.Host/Bullseye.Media.Host.csproj --runtime "linux-$(cat /arch)" \
 && dotnet restore src/Bullseye.Control.Host/Bullseye.Control.Host.csproj --runtime "linux-$(cat /arch)" \
 && dotnet restore src/Bullseye.Ai.Host/Bullseye.Ai.Host.csproj --runtime "linux-$(cat /arch)" -p:BULLSEYE_E2E="$BULLSEYE_E2E"
COPY src/ src/
# The UI text catalogs: the control host embeds locales/<lang>/<ns>.json from the repository's root.
COPY locales/ locales/
# The version and the commit the image is built from: every host's informational version is <BULLSEYE_VERSION>+<BULLSEYE_COMMIT>
# (ProductVersion; --version, system/metrics and the start-up log lines print it). CI passes the git tag without its "v"
# (0.0.0-edge on main) and the commit; deploy/lan.sh passes 0.0.0-lan and its commit. Given neither, the image is
# 0.0.0-dev+unknown, never a bare 1.0.0. A start after a deploy is told apart from a plain restart by it (RunJournal: a clean
# stop is "updated" when the version changed). Declared after the restore, so a new version or commit keeps the restore
# layers cached.
ARG BULLSEYE_VERSION=0.0.0-dev
ARG BULLSEYE_COMMIT=unknown
# The check (deploy/version-check.test.sh runs it): anything else stops the build here, rather than giving an image a version
# nothing can compare.
# - Both are refused whole when they hold a newline or a character outside [0-9A-Za-z.+-]: grep -x below checks line by line.
# - The version is SemVer 2 X.Y.Z[-prerelease]. A build part (1.2.3+abc) is refused on purpose: the commit is the build part.
# - The commit is 7 to 40 lowercase hex digits, or "unknown" when the builder gave none.
RUN case "$BULLSEYE_VERSION$BULLSEYE_COMMIT" in *[!0-9A-Za-z.+-]*) \
      echo "BULLSEYE_VERSION and BULLSEYE_COMMIT may hold only 0-9, A-Z, a-z, '.', '+' and '-', on one line" >&2; exit 1 ;; \
    esac \
 && if ! printf '%s\n' "$BULLSEYE_VERSION" | grep -Eqx '(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(-(0|[1-9][0-9]*|[0-9]*[A-Za-z-][0-9A-Za-z-]*)(\.(0|[1-9][0-9]*|[0-9]*[A-Za-z-][0-9A-Za-z-]*))*)?'; then \
      echo "BULLSEYE_VERSION '$BULLSEYE_VERSION' is not a SemVer version X.Y.Z[-prerelease] (no +build: the commit is that); give a tag without its v" >&2; exit 1; \
    fi \
 && if [ "$BULLSEYE_COMMIT" != unknown ] && ! printf '%s\n' "$BULLSEYE_COMMIT" | grep -Eqx '[0-9a-f]{7,40}'; then \
      echo "BULLSEYE_COMMIT '$BULLSEYE_COMMIT' is not a commit of 7 to 40 lowercase hex digits, nor unknown" >&2; exit 1; \
    fi
# The AI host brings ONNX Runtime's native library for the architecture through the package's runtimes/<rid>/native/. Its
# built-in models.json is not kept beside it: /app/models holds the one copy, with the model files (the models stage).
RUN dotnet publish src/Bullseye.Media.Host/Bullseye.Media.Host.csproj -p:Version="$BULLSEYE_VERSION" -p:SourceRevisionId="$BULLSEYE_COMMIT" \
      --no-restore --configuration Release --runtime "linux-$(cat /arch)" --no-self-contained --output /out/media \
 && dotnet publish src/Bullseye.Control.Host/Bullseye.Control.Host.csproj -p:Version="$BULLSEYE_VERSION" -p:SourceRevisionId="$BULLSEYE_COMMIT" \
      --no-restore --configuration Release --runtime "linux-$(cat /arch)" --no-self-contained --output /out/control \
 && dotnet publish src/Bullseye.Ai.Host/Bullseye.Ai.Host.csproj -p:BULLSEYE_E2E="$BULLSEYE_E2E" -p:Version="$BULLSEYE_VERSION" -p:SourceRevisionId="$BULLSEYE_COMMIT" \
      --no-restore --configuration Release --runtime "linux-$(cat /arch)" --no-self-contained --output /out/ai \
 && rm -rf /out/ai/models \
 && test -s /out/ai/libonnxruntime.so
# Empty directories for the volumes, so that the final stage can copy them with an owner. The e2e image seeds the colorblob
# entry as a custom model of the library (<data>/models/models.json; the control host sends it to the AI host), so detection.model
# can name it, and two fileless plate entries the fake plate family stands for, so the plates do not wait for models; the release
# image seeds nothing.
RUN mkdir -p /out/data /out/recordings /out/updates \
 && if [ "$BULLSEYE_E2E" = true ]; then \
      test -s /out/ai/colorblob.models.json && mkdir -p /out/data/models && mv /out/ai/colorblob.models.json /out/data/models/models.json; \
    elif [ -n "$(find /out -name 'Bullseye.Ai.Testing.dll' -o -name 'colorblob.models.json')" ]; then \
      echo "the release build holds the test detector" >&2; exit 1; \
    fi
# The licences of the AI host's packages, from the restored packages themselves: ONNX Runtime's licence and third-party
# notices, and FFmpeg.AutoGen's licence (FFmpeg's own comes with FFmpeg, in the ffmpeg stage).
RUN <<'EOF'
set -eu
packages="${NUGET_PACKAGES:-$HOME/.nuget/packages}"
mkdir -p /out/licenses/onnxruntime /out/licenses/ffmpeg-autogen
for file in "$packages"/microsoft.ml.onnxruntime/*/LICENSE "$packages"/microsoft.ml.onnxruntime/*/ThirdPartyNotices.txt; do
  test -s "$file"; cp "$file" /out/licenses/onnxruntime/
done
for file in "$packages"/ffmpeg.autogen/*/LICENSE.txt; do
  test -s "$file"; cp "$file" /out/licenses/ffmpeg-autogen/
done
# One version of each, so that the licence copied is the one of the package in the image.
test "$(ls "$packages"/microsoft.ml.onnxruntime | wc -l)" = 1 && test "$(ls "$packages"/ffmpeg.autogen | wc -l)" = 1
EOF
COPY deploy/supervisor.sh /out/supervisor.sh
RUN chmod 0755 /out/supervisor.sh

# FFmpeg for the stills of search and for the AI host: BtbN/FFmpeg-Builds' LGPL build with shared libraries (not the
# static one), so that one copy serves both: the ffmpeg binary is on the PATH and the libraries are in /app/ffmpeg/lib, where the
# AI host links them. It is FFmpeg under the LGPL version 3 (the build is --enable-version3; it is not "2.1 or later"), built
# without --enable-gpl and --enable-nonfree. Only the binary, its libraries and the licence move on: no ffprobe, no ffplay, no
# headers. The ffmpeg binary needs every one of its libraries, so none is dropped.
#
# To update the pin: pick a newer month-end release of https://github.com/BtbN/FFmpeg-Builds/releases, change FFMPEG_RELEASE,
# FFMPEG_BUILD and FFMPEG_COMMIT, copy the two SHA-256 values of the lgpl-shared-9.0 files for linux64 and linuxarm64 from that
# release's checksums.sha256, build the image, rerun deploy/smoke.sh (it runs ffmpeg -version and looks for the licence files) and
# redo gate B8's timing. A hash that does not match fails the build.
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0.403@sha256:de4fe90a98845d75910b9769662465c84de1a934665c431279d1382b2bddc02b AS ffmpeg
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

# The detector model: only the default one, the entry src/Bullseye.Ai.Inference/models.json's "default" names
# (the other entries come later from an admin, and the registry lists them as not present until then). Its
# file comes from the build context's git-ignored models/ folder, which deploy/fetch-models.sh fills from this repository's
# models-<date> release before the build, and is checked against its SHA-256 in models.json; a missing file or another
# hash fails the build and says to run the script. The file, models.json and the model's licence, card and SOURCE.txt go
# on; nothing is downloaded here or at run time.
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0.401@sha256:e70cdb7f80b0348f5cb85f19a8f670fca061f033d57eed12fa003d58b0e06317 AS models
RUN --mount=type=bind,target=/context bash /context/deploy/fetch-models.sh --stage /context /out

# The ASP.NET runtime image, not a chiseled or globalization-invariant one: the account store
# normalises user names with ICU and refuses to start without it, so ICU stays in the image.
FROM mcr.microsoft.com/dotnet/aspnet:10.0.14@sha256:de0ee358cdd672f7017a003bed21e9ac9ed48a27c922a59b18175b6e82fa7fee AS final
# The .NET images ship the unprivileged user "app" with this id.
ARG APP_UID=1654
# The build stage's version, as the image's OCI label too (publish.yml sets the same through its metadata labels).
ARG BULLSEYE_VERSION=0.0.0-dev
LABEL org.opencontainers.image.version="${BULLSEYE_VERSION}"
# Both processes read the same data and key directories: the shared identity of their mutual-TLS
# link (the media core listens on 127.0.0.1:7443, the control plane dials it there), the media
# core's key with the configuration it saved, and the control plane's database and keys.
# A process the runtime ends on a crash leaves a crash report (<dump>.crash.json) and a small dump (type 1: the stacks, no
# heap) in /data/logs/crash, the folder the supervisor makes (Bullseye.Diagnostics.HostLogFolder); the control plane keeps
# the newest dump and deletes reports by the server log days.
ENV DOTNET_gcServer=0 \
    DOTNET_TieredPGO=0 \
    DOTNET_EnableDiagnostics=0 \
    DOTNET_DbgEnableMiniDump=1 \
    DOTNET_DbgMiniDumpType=1 \
    DOTNET_DbgMiniDumpName=/data/logs/crash/%e.%p.%t.dmp \
    DOTNET_EnableCrashReport=1 \
    BULLSEYE_DATA=/data \
    BULLSEYE_KEY_DIR=/data/keys \
    BULLSEYE_RECORDINGS=/recordings \
    BULLSEYE_WEB_ROOT=/app/web
# The control host starts ffmpeg by this name (stills); the AI host links the libraries in /app/ffmpeg/lib and reads its
# built-in models (models.json and the files it names) from /app/models.
ENV PATH="/app/ffmpeg/bin:${PATH}" \
    BULLSEYE_FFMPEG_LIB=/app/ffmpeg/lib \
    BULLSEYE_AI_MODELS=/app/models
COPY --from=build --chown=${APP_UID}:${APP_UID} /out/data /data
COPY --from=build --chown=${APP_UID}:${APP_UID} /out/recordings /recordings
# Update requests and their outcomes, shared with the opt-in updater (deploy/docker-compose.yml): the app's, as /data is.
COPY --from=build --chown=${APP_UID}:${APP_UID} /out/updates /updates
COPY --from=build /out/media /app/media
COPY --from=build /out/control /app/control
COPY --from=build /out/ai /app/ai
COPY --from=web /src/web/dist /app/web
COPY --from=ffmpeg --chown=0:0 /out/ffmpeg /app/ffmpeg
COPY --from=models --chown=0:0 /out/models /app/models
# The licences: FFmpeg's, ONNX Runtime's and FFmpeg.AutoGen's, and each model's (its licence, card and SOURCE.txt).
COPY --from=ffmpeg --chown=0:0 /out/licenses /app/licenses
COPY --from=build --chown=0:0 /out/licenses /app/licenses
COPY --from=models --chown=0:0 /out/licenses /app/licenses
COPY --from=build /out/supervisor.sh /app/supervisor.sh
USER ${APP_UID}
WORKDIR /data
VOLUME ["/data", "/recordings", "/updates"]
# 8443: HTTPS. 8080: a redirect to it, or the one port served behind a reverse proxy. The media
# core's 7443 is on the loopback only and is not exposed.
EXPOSE 8443 8080
# Healthy: the control plane answers GET api/v1/health/ready on the loopback, asked by its own
# executable (the image has no curl). A media core that is away does not make the box unhealthy:
# a restart would stop the recording too; the web app's health indicator says it instead.
# Each check starts a .NET process, so it runs every 2 minutes only (Docker only reports health);
# one check's cost on the smallest box is worth timing. --start-interval (Docker 25 and later; older engines
# ignore it) checks every 5 s during the start period, so the first healthy answer does not wait.
HEALTHCHECK --interval=120s --timeout=10s --start-period=40s --start-interval=5s --retries=3 \
  CMD ["dotnet", "/app/control/Bullseye.Control.Host.dll", "--health"]
STOPSIGNAL SIGTERM
ENTRYPOINT ["/app/supervisor.sh"]
