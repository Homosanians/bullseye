# The updater sidecar (deploy/updater/updater.sh): Alpine with the docker CLI, the compose plugin, curl and cosign. Built from
# the deploy/ folder by .github/workflows/publish.yml beside Bullseye's image, under the same tags with its own name.
# It runs as root: it holds the Docker socket (root on the host anyway) and restores files owned by Bullseye's user. The compose
# file drops every capability but the three the backup and the restore need, and publishes no port.

# cosign, pinned by version and by the SHA-256 of its release binary for each architecture.
FROM --platform=$BUILDPLATFORM alpine:3.24@sha256:f59abe656b692d901e184be3445e084786602108599d2a51d229c0f5a48c71bf AS cosign
ARG TARGETARCH
ARG COSIGN_VERSION=v3.1.5
RUN apk add --no-cache curl \
 && case "$TARGETARCH" in \
      amd64) sum=912502def4baf810eaf36b210a4f51e1da214f9f6d664e2a9a2154cfc67ee0d6 ;; \
      arm64) sum=516893301e9ec0f2594edfcf8f943ec3b3ba96f3aad2b507eff2b71e644e5fca ;; \
      *) echo "no cosign checksum for $TARGETARCH" >&2; exit 1 ;; \
    esac \
 && curl --fail --silent --show-error --location --proto '=https' --tlsv1.2 --retry 2 --output /cosign \
      "https://github.com/sigstore/cosign/releases/download/$COSIGN_VERSION/cosign-linux-$TARGETARCH" \
 && echo "$sum  /cosign" | sha256sum -c - \
 && chmod 0755 /cosign

FROM alpine:3.24@sha256:f59abe656b692d901e184be3445e084786602108599d2a51d229c0f5a48c71bf
ARG BULLSEYE_VERSION=0.0.0-dev
RUN echo "$BULLSEYE_VERSION" | grep -Eq '^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(-[0-9A-Za-z-]+(\.[0-9A-Za-z-]+)*)?$' \
      || { echo "BULLSEYE_VERSION '$BULLSEYE_VERSION' is not X.Y.Z[-prerelease]" >&2; exit 1; } \
 && apk add --no-cache bash curl docker-cli docker-cli-compose
COPY --from=cosign /cosign /usr/local/bin/cosign
COPY --chmod=0755 updater/updater.sh /usr/local/bin/bullseye-updater
# The release tooling's SemVer comparison, which the updater uses to refuse an older release.
COPY --chmod=0755 release/semver-newer.sh /usr/local/bin/semver-newer.sh
ENV BULLSEYE_UPDATER_VERSION=$BULLSEYE_VERSION
LABEL org.opencontainers.image.version=$BULLSEYE_VERSION \
      org.opencontainers.image.title="Bullseye updater"
# Healthy while its heartbeat (written every 10 s) is fresh.
HEALTHCHECK --interval=60s --timeout=5s --start-period=30s CMD find /updates/updater.json -mmin -2 | grep -q . || exit 1
ENTRYPOINT ["/usr/local/bin/bullseye-updater"]
