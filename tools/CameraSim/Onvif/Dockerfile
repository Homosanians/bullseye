# The ONVIF half of CameraSim. Test-only; never part of a release. Built from the repository root.
#
# The base images are the ones the Bullseye image is built on (see the Dockerfile in the
# repository root), pinned by the same tags and digests, so a machine that built one has the
# layers of the other.
FROM mcr.microsoft.com/dotnet/sdk:10.0.401@sha256:e70cdb7f80b0348f5cb85f19a8f670fca061f033d57eed12fa003d58b0e06317 AS build
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY tools/CameraSim/Onvif/CameraSim.Onvif.csproj tools/CameraSim/Onvif/
RUN dotnet restore tools/CameraSim/Onvif/CameraSim.Onvif.csproj
COPY tools/CameraSim/Onvif/ tools/CameraSim/Onvif/
RUN dotnet publish tools/CameraSim/Onvif/CameraSim.Onvif.csproj --no-restore --configuration Release --output /out

FROM mcr.microsoft.com/dotnet/aspnet:10.0.12@sha256:222759b391a1aaf241166672c8f99b2d4ada452e7b5319f3c6e8f265a37b5ad4
# Outside a container the simulator listens on 127.0.0.1 only. Inside one it has to listen on
# every address of the container, and the Compose file decides which ports the host publishes
# and on which of its addresses (127.0.0.1 unless CAMERASIM_BIND says otherwise).
ENV CAMERASIM_ONVIF_BIND=0.0.0.0 \
    DOTNET_gcServer=0
COPY --from=build /out /app
USER ${APP_UID}
ENTRYPOINT ["dotnet", "/app/camerasim-onvif.dll"]
