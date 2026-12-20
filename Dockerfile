# syntax=docker/dockerfile:1
# The one Bullseye image: the media core, the control plane, the AI host with its models and the web app, under a small
# supervisor (deploy/supervisor.sh). The build stages run on the build machine's own architecture
# and cross-publish, so a second architecture needs no emulation; the final stage has no RUN for
# the same reason. The default target (final) is that image, for linux/amd64 and linux/arm64. Two more targets add a GPU runtime
# for the AI host, linux/amd64 only: openvino (Intel GPUs) and cuda (NVIDIA GPUs); see the end of this file.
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

# The GPU images' parts, built only for the openvino and cuda targets (docker build --target openvino|cuda; publish.yml builds
# them for linux/amd64 alone). The default image never reads these stages, so it neither waits for nor holds any of them.
#
# The OpenVINO plugin execution provider: the package Intel.ML.OnnxRuntime.EP.OpenVINO at the version Directory.Packages.props
# pins (the one the AI host's plugin registration is tested with; NuGet checks the package's signature), restored on its own
# and copied whole: the plugin, the OpenVINO runtime with its CPU, GPU and NPU plugins, and TBB. It has no linux-arm64 build.
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0.403@sha256:de4fe90a98845d75910b9769662465c84de1a934665c431279d1382b2bddc02b AS openvino-ep
WORKDIR /p
COPY Directory.Packages.props ./
RUN <<'EOF'
set -eu
cat >ep.csproj <<'XML'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
  <ItemGroup><PackageReference Include="Intel.ML.OnnxRuntime.EP.OpenVINO" /></ItemGroup>
</Project>
XML
NUGET_PACKAGES=/nuget dotnet restore ep.csproj --runtime linux-x64
test "$(ls /nuget/intel.ml.onnxruntime.ep.openvino | wc -l)" = 1
native="$(echo /nuget/intel.ml.onnxruntime.ep.openvino/*/runtimes/linux-x64/native)"
mkdir -p /out/openvino /out/licenses/openvino
cp -a "$native"/. /out/openvino/
test -s /out/openvino/libonnxruntime_providers_openvino_plugin.so
mv /out/openvino/third-party-programs.txt /out/licenses/openvino/
cat >/out/licenses/openvino/SOURCE.txt <<TXT
The OpenVINO execution provider plugin for ONNX Runtime and the OpenVINO runtime it bundles, from the NuGet package
Intel.ML.OnnxRuntime.EP.OpenVINO $(basename "$(dirname "$(dirname "$(dirname "$native")")")") (MIT; https://www.nuget.org/packages/Intel.ML.OnnxRuntime.EP.OpenVINO).
OpenVINO is under the Apache License 2.0 (https://github.com/openvinotoolkit/openvino); the third-party notices it ships are in
third-party-programs.txt beside this file. The files are used as published; nothing was changed.
TXT
EOF

# Intel's GPU compute runtime (OpenCL and Level Zero), which OpenVINO's GPU plugin needs to see an Intel GPU: two lines of it,
# so that every Intel GPU OpenVINO supports is covered.
# - The current one, for Xe graphics on: 11th-generation Core (Tiger Lake) and later, N100 and the other Alder Lake-N, Arc.
# - The legacy1 one (24.35), Intel's frozen line for the older graphics (Skylake to Ice Lake);
#   its packages are named apart (-legacy1, IGC 1.x) so the two install side by side.
# Each .deb is Intel's GitHub release asset, checked against its SHA-256 (the release pages list them). To update: take the
# newest compute-runtime release and the IGC release its notes name, copy their .deb names and SHA-256, build the openvino
# image and start it on an Intel machine: the AI host's log must name openvino-gpu as the detector's device.
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0.403@sha256:de4fe90a98845d75910b9769662465c84de1a934665c431279d1382b2bddc02b AS intel-gpu
RUN <<'EOF'
set -eu
mkdir /debs
while read -r url sha; do
  [ -n "$url" ] || continue
  file="/debs/$(basename "$url")"
  curl -fsSL -o "$file" "$url"
  echo "$sha  $file" | sha256sum -c -
done <<'LIST'
https://github.com/intel/compute-runtime/releases/download/26.44.40734.8/intel-opencl-icd_26.44.40734.8-0_amd64.deb 9d54a23957cb695a9602d389e70d124b3734331a732e7e20074bb6894e221d22
https://github.com/intel/compute-runtime/releases/download/26.44.40734.8/libze-intel-gpu1_26.44.40734.8-0_amd64.deb 9e0a335ffeee6d38974b275d074ef2a95c48ddddbd507af810418857278e8142
https://github.com/intel/compute-runtime/releases/download/26.44.40734.8/libigdgmm12_22.10.2_amd64.deb 053fceadb84a1d2f9a30a0d1bc9b16424b3f1a90cc49900fcd80aadcf25c8a4d
https://github.com/intel/intel-graphics-compiler/releases/download/v2.43.9/intel-igc-core-2_2.43.9+23453_amd64.deb 552916f771d8ec69a04e88f7c5a760f29c9cb2302dbf721ebde2144eae94817f
https://github.com/intel/intel-graphics-compiler/releases/download/v2.43.9/intel-igc-opencl-2_2.43.9+23453_amd64.deb aec09bf2e1f30f6bfb79597a42b3f7d9935c5835c5cfbf863f28ceff48fc88d6
https://github.com/intel/compute-runtime/releases/download/24.35.30872.36/intel-opencl-icd-legacy1_24.35.30872.36_amd64.deb bbe71e4f414259e06a10cde72c29a2bd78d41b2bb2f6f8463b1806797fe66e85
https://github.com/intel/compute-runtime/releases/download/24.35.30872.36/intel-level-zero-gpu-legacy1_1.5.30872.36_amd64.deb 40dfbd15ab62de036a00824b304a2aa1fa2d81ad60ef83da09cfe3c5a80c429f
https://github.com/intel/intel-graphics-compiler/releases/download/igc-1.0.17537.24/intel-igc-core_1.0.17537.24_amd64.deb c1e1ecdfe2064c047c552651cfdcdafc504f2033afafba65654338b880048b67
https://github.com/intel/intel-graphics-compiler/releases/download/igc-1.0.17537.24/intel-igc-opencl_1.0.17537.24_amd64.deb dd016400f87fa2b6a9fa9fbcca7eb4a2629174a29de679709f9bec5cede88b0e
LIST
EOF

# ONNX Runtime built with CUDA 12.8, at the same version as the Microsoft.ML.OnnxRuntime package the AI host is built with:
# the GitHub release's linux-x64-gpu_cuda12 tarball, checked against its SHA-256. CUDA 12, not the NuGet GPU package's CUDA 13:
# CUDA 12.8 runs on NVIDIA drivers from 525 on (CUDA's minor-version compatibility) and on Maxwell and Pascal cards, which
# CUDA 13 drops. The cuda image replaces the AI host's CPU-only libonnxruntime.so with this one (the same C API, so the
# managed package is unchanged) and adds the CUDA provider beside it. TensorRT's provider is left out: it needs TensorRT.
# To update: change ORT_CUDA_VERSION with the Microsoft.ML.OnnxRuntime version in Directory.Packages.props (the build checks
# they match) and copy the tarball's SHA-256 from the release's asset list.
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0.403@sha256:de4fe90a98845d75910b9769662465c84de1a934665c431279d1382b2bddc02b AS ort-cuda
ARG ORT_CUDA_VERSION=1.30.0
ARG ORT_CUDA_SHA256=f9886932ee7bb0b4d3fcab736a392d4ff5efaa0672b47f19f0cec03437cf64f1
# NVIDIA's apt keyring package for Ubuntu 24.04, checked against the SHA-256 its repository lists; apt then checks the packages.
ARG CUDA_KEYRING_SHA256=d2a6b11c096396d868758b86dab1823b25e14d70333f1dfa74da5ddaf6a06dba
COPY Directory.Packages.props /p/
RUN <<'EOF'
set -eu
grep -qF "<PackageVersion Include=\"Microsoft.ML.OnnxRuntime\" Version=\"$ORT_CUDA_VERSION\" />" /p/Directory.Packages.props \
  || { echo "ORT_CUDA_VERSION $ORT_CUDA_VERSION is not the Microsoft.ML.OnnxRuntime version of Directory.Packages.props" >&2; exit 1; }
name="onnxruntime-linux-x64-gpu_cuda12-$ORT_CUDA_VERSION"
curl -fsSL -o /tmp/ort.tgz "https://github.com/microsoft/onnxruntime/releases/download/v$ORT_CUDA_VERSION/$name.tgz"
echo "$ORT_CUDA_SHA256  /tmp/ort.tgz" | sha256sum -c -
mkdir /x /out /out/ort /out/licenses /out/licenses/onnxruntime-cuda
tar -xzf /tmp/ort.tgz -C /x --strip-components=1
cp /x/lib/libonnxruntime.so."$ORT_CUDA_VERSION" /out/ort/libonnxruntime.so
cp /x/lib/libonnxruntime_providers_shared.so /x/lib/libonnxruntime_providers_cuda.so /out/ort/
cp /x/LICENSE /x/ThirdPartyNotices.txt /out/licenses/onnxruntime-cuda/
echo "ONNX Runtime $ORT_CUDA_VERSION built with CUDA 12: https://github.com/microsoft/onnxruntime/releases/download/v$ORT_CUDA_VERSION/$name.tgz" \
  >/out/licenses/onnxruntime-cuda/SOURCE.txt
curl -fsSL -o /out/cuda-keyring.deb https://developer.download.nvidia.com/compute/cuda/repos/ubuntu2404/x86_64/cuda-keyring_1.1-1_all.deb
echo "$CUDA_KEYRING_SHA256  /out/cuda-keyring.deb" | sha256sum -c -
EOF

# The ASP.NET runtime image, not a chiseled or globalization-invariant one: the account store
# normalises user names with ICU and refuses to start without it, so ICU stays in the image.
FROM mcr.microsoft.com/dotnet/aspnet:10.0.14@sha256:de0ee358cdd672f7017a003bed21e9ac9ed48a27c922a59b18175b6e82fa7fee AS app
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

# The GPU images, linux/amd64 only (the parts above have no arm64 build): the default image with the detector's GPU runtime
# added, built with --target openvino or --target cuda and published as the version's tag with -openvino or -cuda after it.
# Unlike the default image they have a RUN (apt): they are built only for the build machine's own architecture, so it runs
# natively. Without the GPU they start and detect on the CPU like the default image; the AI host logs each device it passed
# over, with the reason (no GPU passed in, no driver), at its first load of a model.
#
# OpenVINO, for Intel GPUs (and Intel CPUs, where it is faster than ONNX Runtime's own CPU provider): the plugin and its runtime
# in /app/openvino, and Intel's compute runtime with the OpenCL loader through apt. The device order tries the GPU, then
# OpenVINO on the CPU, then ONNX Runtime's CPU provider. The GPU is passed in with /dev/dri and its render group
# (deploy/docker-compose.yml).
FROM app AS openvino
ARG APP_UID=1654
USER root
RUN --mount=type=bind,from=intel-gpu,source=/debs,target=/debs \
    apt-get update \
 && apt-get install --no-install-recommends --yes ocl-icd-libopencl1 /debs/*.deb \
 && rm -rf /var/lib/apt/lists/*
COPY --from=openvino-ep --chown=0:0 /out/openvino /app/openvino
COPY --from=openvino-ep --chown=0:0 /out/licenses /app/licenses
ENV BULLSEYE_IMAGE_VARIANT=openvino \
    BULLSEYE_OPENVINO_EP_LIBRARY=/app/openvino/libonnxruntime_providers_openvino_plugin.so \
    BULLSEYE_AI_DEVICES=openvino-gpu,openvino-cpu,cpu
USER ${APP_UID}

# CUDA, for NVIDIA GPUs: ONNX Runtime's CUDA 12 build in place of the CPU-only one, with the CUDA runtime, cuBLAS, cuRAND and
# cuDNN 9 from NVIDIA's apt repository, pinned. The driver (libcuda) is the host's: the NVIDIA Container Toolkit mounts it when
# the GPU is passed in (deploy/docker-compose.yml), and the variables below ask it for the compute libraries only. The device
# order tries CUDA, then the CPU. The build checks that the CUDA provider finds every library it links but the driver's.
FROM app AS cuda
ARG APP_UID=1654
USER root
RUN --mount=type=bind,from=ort-cuda,source=/out/cuda-keyring.deb,target=/tmp/cuda-keyring.deb \
    dpkg -i /tmp/cuda-keyring.deb \
 && apt-get update \
 && apt-get install --no-install-recommends --yes \
      cuda-cudart-12-8=12.8.90-1 libcublas-12-8=12.8.5.5-1 libcurand-12-8=10.3.9.90-1 libcudnn9-cuda-12=9.29.0.40-1 \
 && rm -rf /var/lib/apt/lists/*
COPY --from=ort-cuda --chown=0:0 /out/ort/ /app/ai/
COPY --from=ort-cuda --chown=0:0 /out/licenses /app/licenses
RUN missing="$(ldd /app/ai/libonnxruntime_providers_cuda.so | awk '/not found/ { print $1 }' | grep -vx 'libcuda.so.1' || true)" \
 && { [ -z "$missing" ] || { echo "the CUDA provider does not find: $missing" >&2; exit 1; }; } \
 && ldconfig -p | grep -q 'libcudnn.so.9 ' || { echo "cuDNN 9 is not on the library path" >&2; exit 1; }
ENV BULLSEYE_IMAGE_VARIANT=cuda \
    BULLSEYE_AI_DEVICES=cuda,cpu \
    NVIDIA_VISIBLE_DEVICES=all \
    NVIDIA_DRIVER_CAPABILITIES=compute,utility
USER ${APP_UID}

# The default image, last so that a plain `docker build .` builds it: CPU only, linux/amd64 and linux/arm64.
FROM app AS final
