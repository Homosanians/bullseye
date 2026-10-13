# syntax=docker/dockerfile:1
# The one Bullseye image. The build stage runs on the build machine's own architecture and
# cross-publishes, so a second architecture needs no emulation; the final stage has no RUN for
# the same reason. Only linux/amd64 is built and published until the repository is public.

FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG TARGETARCH
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/ src/
# Docker names the architectures amd64 and arm64; dotnet names them x64 and arm64.
RUN case "$TARGETARCH" in amd64) arch=x64 ;; arm64) arch=arm64 ;; *) echo "unsupported architecture: $TARGETARCH" >&2; exit 1 ;; esac \
 && dotnet publish src/Bullseye.Media.Host/Bullseye.Media.Host.csproj \
      --configuration Release --os linux --arch "$arch" --no-self-contained --output /out/media
# Empty directories for the volumes, so that the final stage can copy them with an owner.
RUN mkdir -p /out/data /out/recordings /out/config

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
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
# Recorder-only preview: healthy means a segment file was written to in the last two minutes.
# Task 30 replaces this with a request to the control plane.
HEALTHCHECK --interval=30s --timeout=10s --start-period=60s --retries=3 \
  CMD find /recordings -name '*.mp4' -mmin -2 | grep -q . || exit 1
STOPSIGNAL SIGTERM
ENTRYPOINT ["dotnet", "/app/media/Bullseye.Media.Host.dll", "/config/media.json"]
