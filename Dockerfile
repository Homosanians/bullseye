# syntax=docker/dockerfile:1
# The one Bullseye image. The build stage runs on the build machine's own architecture and
# cross-publishes, so a second architecture needs no emulation; the final stage has no RUN for
# the same reason. Only linux/amd64 is built and published until the repository is public.
#
# The base images are pinned by exact tag and digest (the digest is of the multi-architecture
# index). Dependabot (.github/dependabot.yml) proposes new ones; to update by hand, read the
# digest with: docker buildx imagetools inspect mcr.microsoft.com/dotnet/sdk:<tag>

# Only the project files of src/, with their directories: lets the restore layer be cached until
# a project file or a package version changes, whatever projects Bullseye.Media.Host comes to use.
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
RUN dotnet restore src/Bullseye.Media.Host/Bullseye.Media.Host.csproj --runtime "linux-$(cat /arch)"
COPY src/ src/
RUN dotnet publish src/Bullseye.Media.Host/Bullseye.Media.Host.csproj \
      --no-restore --configuration Release --runtime "linux-$(cat /arch)" --no-self-contained --output /out/media
# Empty directories for the volumes, so that the final stage can copy them with an owner.
RUN mkdir -p /out/data /out/recordings /out/config

FROM mcr.microsoft.com/dotnet/aspnet:10.0.12@sha256:222759b391a1aaf241166672c8f99b2d4ada452e7b5319f3c6e8f265a37b5ad4 AS final
# The .NET images ship the unprivileged user "app" with this id.
ARG APP_UID=1654
ENV DOTNET_gcServer=0 \
    DOTNET_TieredPGO=0 \
    DOTNET_EnableDiagnostics=0
COPY --from=build --chown=${APP_UID}:${APP_UID} /out/data /data
COPY --from=build --chown=${APP_UID}:${APP_UID} /out/recordings /recordings
COPY --from=build /out/config /config
COPY --from=build /out/media /app/media
USER ${APP_UID}
WORKDIR /data
VOLUME ["/data", "/recordings"]
# Recorder-only preview: healthy means some segment file, finished or still being written, was
# modified in the last two minutes; find stops at the first one. A segment is written as it grows,
# so this holds for any segment length. Task 30 replaces this with a request to the control plane.
# --start-interval (Docker 25 and later; older engines ignore it) checks every 5 s during the
# start period, so the first healthy answer does not wait a whole interval.
HEALTHCHECK --interval=30s --timeout=10s --start-period=60s --start-interval=5s --retries=3 \
  CMD find /recordings -name '*.mp4*' -mmin -2 -print -quit | grep -q . || exit 1
STOPSIGNAL SIGTERM
ENTRYPOINT ["dotnet", "/app/media/Bullseye.Media.Host.dll", "/config/media.json"]
