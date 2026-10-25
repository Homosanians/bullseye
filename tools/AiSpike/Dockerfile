# syntax=docker/dockerfile:1
# Block 1d, Task 1: the spike image. It is built like the product image will be: the same aspnet base (digest), the
# build stages download and check everything, and the final stage has no RUN. Build it only on the build machine.
#
#   docker build -t bullseye-dev/aispike:<short sha> -f tools/AiSpike/Dockerfile \
#     --build-context models=<folder with the .onnx files> .
#
# Every download is checked against a SHA-256 written here. The owner's clips and the captured units are not in the
# image; Compose mounts them at /app/fixtures.

# The published spike (linux-x64), with the native libraries of ONNX Runtime and of the OpenVINO plugin split out so
# that the final stage copies each component in a layer of its own (the sizes are the image growth, verdict V4).
FROM mcr.microsoft.com/dotnet/sdk:10.0.401@sha256:e70cdb7f80b0348f5cb85f19a8f670fca061f033d57eed12fa003d58b0e06317 AS build
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/ src/
COPY tools/AiSpike/ tools/AiSpike/
RUN dotnet publish tools/AiSpike/AiSpike.csproj --configuration Release --runtime linux-x64 --no-self-contained --output /out/app \
 && mkdir -p /out/ort /out/ov \
 && mv /out/app/libonnxruntime.so /out/app/libonnxruntime_providers_shared.so /out/ort/ \
 && mv /out/app/libopenvino* /out/app/libtbb* /out/app/libhwloc* /out/app/libonnxruntime_providers_openvino_plugin* /out/app/cache.json /out/app/third-party-programs.txt /out/ov/ \
 && ls -la /out/ort /out/ov

# BtbN's LGPL shared FFmpeg 9.0 (the same release as 1c D21): the libraries and the ffmpeg binary.
FROM mcr.microsoft.com/dotnet/sdk:10.0.401@sha256:e70cdb7f80b0348f5cb85f19a8f670fca061f033d57eed12fa003d58b0e06317 AS ffmpeg
ARG FFMPEG_TAR=ffmpeg-n9.0.2-17-g2a571b6068-linux64-lgpl-shared-9.0.tar.xz
ARG FFMPEG_SHA256=7a1ba2af36e5beeb98151e766a903b1d115f2206a86571f17f873cd7292c424f
# The SDK image has no xz. The xz binary comes from Ubuntu's xz-utils package, fetched by hash and unpacked with dpkg-deb -x
# (a build-stage tool only; the image's own liblzma5 serves it).
RUN curl -fsSL -o /tmp/xz-utils.deb "https://archive.ubuntu.com/ubuntu/pool/main/x/xz-utils/xz-utils_5.6.1%2Breally5.4.5-1ubuntu0.4_amd64.deb" \
 && echo "18ef3c30308990626cfbda8b6336ef6ef5a412d1991bdad0cdaa226fd2041ffe  /tmp/xz-utils.deb" | sha256sum -c - \
 && mkdir /xz && dpkg-deb -x /tmp/xz-utils.deb /xz \
 && curl -fsSL -o /tmp/ffmpeg.tar.xz "https://github.com/BtbN/FFmpeg-Builds/releases/download/autobuild-2026-09-30-13-08/${FFMPEG_TAR}" \
 && echo "${FFMPEG_SHA256}  /tmp/ffmpeg.tar.xz" | sha256sum -c - \
 && /xz/usr/bin/xz -dk /tmp/ffmpeg.tar.xz \
 && mkdir /x && tar -xf /tmp/ffmpeg.tar -C /x --strip-components=1 \
 && mkdir -p /out/ffmpeg/bin /out/licenses/ffmpeg \
 && cp -a /x/lib /out/ffmpeg/lib && cp /x/bin/ffmpeg /out/ffmpeg/bin/ffmpeg \
 && cp /x/LICENSE.txt /out/licenses/ffmpeg/ \
 && ls /x /out/ffmpeg/lib

# Intel's GPU compute runtime (OpenCL and Level Zero), its graphics compiler and the free VA-API media driver, as .deb
# files checked and unpacked with dpkg-deb -x. Compute runtime, graphics compiler and gmmlib come from Intel's GitHub
# releases; the media driver, libva, the OpenCL ICD loader and libdrm come from Ubuntu 24.04 (the base image's suite).
# Never intel-media-va-driver-non-free.
FROM mcr.microsoft.com/dotnet/sdk:10.0.401@sha256:e70cdb7f80b0348f5cb85f19a8f670fca061f033d57eed12fa003d58b0e06317 AS intel
RUN <<'EOF'
set -eu
mkdir /debs && cd /debs
CR=https://github.com/intel/compute-runtime/releases/download/26.35.39758.10
IGC=https://github.com/intel/intel-graphics-compiler/releases/download/v2.41.5
UB=https://archive.ubuntu.com/ubuntu/pool
cat > SHA256SUMS <<'SUMS'
61712caaddeba3d38e4f79e2a0fb23fea25596ca2d72c3144c6eea2331ec4301  intel-opencl-icd_26.35.39758.10-0_amd64.deb
c19a641b953d55aebbf1d51bec364a84bf629f985e02fbbe6dc70224c0e88470  libze-intel-gpu1_26.35.39758.10-0_amd64.deb
6031a63d6e8a12ce61c14efc15f2c8e727061286e3820b8594e6d00615e04d54  libigdgmm12_22.10.0_amd64.deb
0a6e64a663ae65a0fa02d6912ae3b6b37cf85b90c21cc423fd9fef70aaf4f628  intel-igc-core-2_2.41.5+22716_amd64.deb
779e1b9e88098eb25711e9a8f67c2752665bad22f134aa40ed5649f6e1b87058  intel-igc-opencl-2_2.41.5+22716_amd64.deb
8031503e41265aff7c4cf16071eba5dca82c90335cc1913139a7685f479eae20  intel-media-va-driver_24.1.0+dfsg1-1ubuntu0.2_amd64.deb
a8ff8d3d16dba715cd24d67c0f8787016194fcee0dee20344a92d057577c0b40  libva2_2.20.0-2ubuntu0.2_amd64.deb
7919c889e0bc8221dcfb595bc0707959354a5404cc1d9b818f85fc43914ca0d4  libva-drm2_2.20.0-2ubuntu0.2_amd64.deb
6d98029b06335bc23166834719ac5e697bcb4a136b40eebc263dfe481e05839b  ocl-icd-libopencl1_2.3.2-1build1_amd64.deb
4d3e858dd57be617c49d87c5ddcdb35df744a4f0a559981256ae2ba174718584  libdrm2_2.4.125-1ubuntu0.1~24.04.2_amd64.deb
847195765b9ef7e7886677aeae9987aa54e496758b4e6e5a4ed2cb580b252244  libdrm-intel1_2.4.125-1ubuntu0.1~24.04.2_amd64.deb
87a3b1c2a09f54d229e5e1f5424adc806e8f99bbb8aa8c8dea114b727f7a5a96  libpciaccess0_0.17-3ubuntu0.24.04.3_amd64.deb
SUMS
curl -fsSLO "$CR/intel-opencl-icd_26.35.39758.10-0_amd64.deb"
curl -fsSLO "$CR/libze-intel-gpu1_26.35.39758.10-0_amd64.deb"
curl -fsSLO "$CR/libigdgmm12_22.10.0_amd64.deb"
curl -fsSL -o "intel-igc-core-2_2.41.5+22716_amd64.deb" "$IGC/intel-igc-core-2_2.41.5%2B22716_amd64.deb"
curl -fsSL -o "intel-igc-opencl-2_2.41.5+22716_amd64.deb" "$IGC/intel-igc-opencl-2_2.41.5%2B22716_amd64.deb"
curl -fsSL -o "intel-media-va-driver_24.1.0+dfsg1-1ubuntu0.2_amd64.deb" "$UB/universe/i/intel-media-driver/intel-media-va-driver_24.1.0%2Bdfsg1-1ubuntu0.2_amd64.deb"
curl -fsSL -o "libva2_2.20.0-2ubuntu0.2_amd64.deb" "$UB/universe/libv/libva/libva2_2.20.0-2ubuntu0.2_amd64.deb"
curl -fsSL -o "libva-drm2_2.20.0-2ubuntu0.2_amd64.deb" "$UB/universe/libv/libva/libva-drm2_2.20.0-2ubuntu0.2_amd64.deb"
curl -fsSL -o "ocl-icd-libopencl1_2.3.2-1build1_amd64.deb" "$UB/universe/o/ocl-icd/ocl-icd-libopencl1_2.3.2-1build1_amd64.deb"
curl -fsSL -o "libdrm2_2.4.125-1ubuntu0.1~24.04.2_amd64.deb" "$UB/main/libd/libdrm/libdrm2_2.4.125-1ubuntu0.1~24.04.2_amd64.deb"
curl -fsSL -o "libdrm-intel1_2.4.125-1ubuntu0.1~24.04.2_amd64.deb" "$UB/main/libd/libdrm/libdrm-intel1_2.4.125-1ubuntu0.1~24.04.2_amd64.deb"
curl -fsSL -o "libpciaccess0_0.17-3ubuntu0.24.04.3_amd64.deb" "$UB/main/libp/libpciaccess/libpciaccess0_0.17-3ubuntu0.24.04.3_amd64.deb"
sha256sum -c SHA256SUMS
mkdir /x
for d in *.deb; do dpkg-deb -x "$d" /x; done
mkdir -p /out/intel/lib/dri /out/etc/OpenCL/vendors /out/licenses/intel
# Flatten the shared libraries into /app/intel/lib (symlinks kept); the iHD driver goes to dri/.
find /x -name 'iHD_drv_video.so' -exec cp -a {} /out/intel/lib/dri/ ';'
find /x \( -type f -o -type l \) -name '*.so*' ! -name 'iHD_drv_video.so' ! -path '*/dri/*' -exec cp -a {} /out/intel/lib/ ';'
# The ICD names the absolute path.
echo /app/intel/lib/libigdrcl.so > /out/etc/OpenCL/vendors/intel.icd
# Each package's copyright file.
for d in /x/usr/share/doc/*; do n=$(basename "$d"); mkdir -p "/out/licenses/intel/$n"; cp -a "$d"/copyright* "/out/licenses/intel/$n/" 2>/dev/null || true; done
ls -la /out/intel/lib /out/intel/lib/dri
EOF

# The final stage has no RUN. It runs as the image's unprivileged user, as the product image does.
FROM mcr.microsoft.com/dotnet/aspnet:10.0.12@sha256:222759b391a1aaf241166672c8f99b2d4ada452e7b5319f3c6e8f265a37b5ad4 AS final
ARG APP_UID=1654
ENV DOTNET_gcServer=0 \
    DOTNET_TieredPGO=0 \
    DOTNET_EnableDiagnostics=0 \
    DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1 \
    LD_LIBRARY_PATH=/app/intel/lib:/app/ffmpeg/lib \
    FFMPEG_LIB=/app/ffmpeg/lib \
    LIBVA_DRIVERS_PATH=/app/intel/lib/dri \
    LIBVA_DRIVER_NAME=iHD
# One COPY per component, so that docker history gives each its size.
COPY --from=build /out/app /app/aispike
COPY --from=build /out/ort/ /app/aispike/
# OpenVINOEp.GetLibraryPath() looks for the plugin in runtimes/linux-x64/native next to the assembly.
COPY --from=build /out/ov/ /app/aispike/runtimes/linux-x64/native/
COPY --from=ffmpeg /out/ffmpeg /app/ffmpeg
COPY --from=intel /out/intel /app/intel
COPY --from=intel /out/etc/OpenCL /etc/OpenCL
COPY --from=ffmpeg /out/licenses /app/licenses
COPY --from=intel /out/licenses /app/licenses
COPY --from=models / /app/models
USER ${APP_UID}
WORKDIR /app/aispike
ENTRYPOINT ["dotnet", "/app/aispike/aispike.dll"]
