#!/usr/bin/env bash
# FFmpeg's shared libraries for the AI host's decoder tests (block 1d, Task 8): BtbN's lgpl-shared 9.0 build, the same pin as the
# image's ffmpeg stage (Dockerfile; keep the two in step). It downloads the tarball once into <cache>, checks its SHA-256, unpacks
# it and prints the library directory, for BULLSEYE_FFMPEG_LIB. Linux x64 and arm64 only.
#
#   lib=$(bash tools/ci/fetch-ffmpeg-libs.sh "$RUNNER_TEMP/ffmpeg")
set -euo pipefail

FFMPEG_RELEASE=autobuild-2026-09-30-13-08
FFMPEG_BUILD=n9.0.2-17-g2a571b6068
FFMPEG_SHA256_AMD64=7a1ba2af36e5beeb98151e766a903b1d115f2206a86571f17f873cd7292c424f
FFMPEG_SHA256_ARM64=1aa02c59afe06dea2602b40517a5cb75c0ff6d524f217b5aea1f0ca07977cd51

cache="${1:?usage: fetch-ffmpeg-libs.sh <cache directory>}"
case "$(uname -m)" in
  x86_64) kind=linux64; sha="$FFMPEG_SHA256_AMD64" ;;
  aarch64) kind=linuxarm64; sha="$FFMPEG_SHA256_ARM64" ;;
  *) echo "fetch-ffmpeg-libs.sh: no pinned FFmpeg build for $(uname -m)" >&2; exit 1 ;;
esac

file="ffmpeg-${FFMPEG_BUILD}-${kind}-lgpl-shared-9.0.tar.xz"
unpacked="$cache/${FFMPEG_BUILD}-${kind}"
if [ ! -f "$unpacked/.checked" ]; then
  mkdir -p "$cache"
  tarball="$cache/$file"
  if [ ! -f "$tarball" ] || ! echo "${sha}  $tarball" | sha256sum -c --quiet - >/dev/null 2>&1; then
    curl -fsSL -o "$tarball.part" "https://github.com/BtbN/FFmpeg-Builds/releases/download/${FFMPEG_RELEASE}/${file}"
    mv "$tarball.part" "$tarball"
  fi
  echo "${sha}  $tarball" | sha256sum -c --quiet - >&2
  rm -rf "$unpacked"
  mkdir -p "$unpacked"
  tar -xJf "$tarball" -C "$unpacked" --strip-components=1
  touch "$unpacked/.checked"
fi

echo "$unpacked/lib"
