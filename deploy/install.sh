#!/usr/bin/env bash
# Installs Bullseye on one Linux server with Docker: the compose file and .env of one release, checked, in a folder of their
# own, then starts it. The Installation page (docs/src/content/docs/installation.md) has the one-liner and the "download, read, run" way.
# show_help below says what it does and takes (install.sh --help; piped, bash -s -- --help). Nothing in the release's files
# is run; values are read from them with strict patterns.
#
# BULLSEYE_INSTALL_ROOT is for its tests (deploy/install.test.sh): a fake root for /etc/timezone, /dev/dri, /sys/class/drm and
# /dev/tty.
set -euo pipefail

# The help is text of its own, not this file's header: under curl | bash there is no file to read.
show_help() {
  cat <<'HELP'
Installs Bullseye: one release's compose file and .env, checked, in a folder of their own; then starts it.

  install.sh [--dir /opt/bullseye] [--version X.Y.Z|latest] [--updater yes|no] [--address A]
             [--gpu auto|intel|nvidia|none] [--skip-signature-check] [--yes]
  Piped:  curl -fsSL https://github.com/Homosanians/bullseye/releases/latest/download/install.sh | sudo bash -s -- [options]

  --dir        The install folder, /opt/bullseye unless set: absolute, empty or new, without . or .. parts.
  --version    The release. latest (the default) is the newest stable release. A staging build is never latest:
               install one by its name, --version X.Y.Z-staging.N. .env always gets the exact
               version, so an update is a change you make.
  --channel    stable or staging. It follows the version, so it is never needed; staging with a stable version is refused.
  --updater    Turn on the updater, which holds the Docker socket (full control of Docker). Asked; default no.
               Only for a release that has it.
  --address    This server's LAN address for its HTTPS certificate. By default the private IPv4 of the default route.
  --gpu        The GPU that runs detection. auto (the default) offers the one it finds: an NVIDIA GPU when Docker has the
               NVIDIA Container Toolkit (the -cuda image), else an Intel GPU (the -openvino image). intel or nvidia
               insists on it; none keeps the default image, which detects on the CPU. GPU images are amd64 only.
  --skip-signature-check
               Turns tamper protection OFF: neither the files nor the image are verified. Only for a server
               where cosign cannot be installed; every signed release otherwise needs cosign.
  --yes        Ask nothing; take the defaults. Questions are read from the terminal, never from standard input.

Before writing anything it checks: Linux on amd64 or arm64; root, or a user who reaches Docker; Compose 2.17 or newer; no
Bullseye on this server yet. Every release from 0.1.0 (the first public one) on, its prereleases such as 0.1.0-rc.1 too,
has a signed SHA256SUMS (cosign): that signature must be there and verify first, then each file is checked against
SHA256SUMS, then the image's signature and digest; any failure stops the install. A release before 0.1.0, published while
the repository was private, has no
signatures: the script says so and checks the files against SHA256SUMS alone, which shows they are the files the release
lists, not who made them. An existing install is never changed: a rerun says how to
update and exits 0.

Exit codes: 0 installed or already installed; 1 a check failed; 2 an option, machine or terminal it does not support.
HELP
}

repo="Homosanians/bullseye"
image_repo="ghcr.io/homosanians/bullseye"
compose_contract=1
# The first public release, v0.1.0: it and every release after it are signed, so they are never installed without a verifying
# signature. Only an earlier one, published while the repository was private, may be unsigned.
FIRST_SIGNED_VERSION=0.1.0
# An uncommented service line "profiles: [updater]", quoted or not: the release has the updater. deploy/install.test.sh holds
# the repository's compose file to this pattern.
updater_profile='^[[:space:]]+profiles:[[:space:]]*\[[[:space:]]*["'\'']?updater["'\'']?[[:space:]]*\]'
semver='(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(-[0-9A-Za-z-]+(\.[0-9A-Za-z-]+)*)?'

root="${BULLSEYE_INSTALL_ROOT:-}"
dir="/opt/bullseye" version="latest" channel="stable" updater="" address="" assume_yes=0 skip_signature=0 gpu=auto
tmp="" image_digest="" updater_digest="" tz="UTC" updater_supported=0 signed=0 arch=""
# The GPU image chosen (openvino or cuda; empty for the default image), and the render node's group for an Intel GPU.
variant="" render_gid=""

# "sudo " when run through sudo: .env is then root's alone (mode 600), and every compose command reads it.
as_user() { if [ "$(id -u)" -eq 0 ] && [ -n "${SUDO_USER:-}" ]; then printf 'sudo '; fi; }
say() { printf '%s\n' "$*"; }
die() { printf 'install.sh: %s\n' "$*" >&2; exit 1; }
usage() { printf 'install.sh: %s (see the header of this script)\n' "$*" >&2; exit 2; }
cleanup() { if [ -n "$tmp" ]; then rm -rf -- "$tmp"; fi; }

parse_args() {
  while [ $# -gt 0 ]; do
    case "$1" in
      --yes) assume_yes=1; shift; continue ;;
      --skip-signature-check) skip_signature=1; shift; continue ;;
      -h | --help) show_help; exit 0 ;;
    esac
    [ $# -ge 2 ] || usage "$1 needs a value"
    case "$1" in
      --dir) dir="$2" ;;
      --version) version="${2#v}" ;;
      --channel) channel="$2" ;;
      --updater) updater="$2" ;;
      --address) address="$2" ;;
      --gpu) gpu="$2" ;;
      *) usage "unknown argument $1" ;;
    esac
    shift 2
  done
  # Absolute, not /, no empty, . or .. parts, once one trailing slash is stripped: the folder named is the folder written.
  dir="${dir%/}"
  [[ "$dir" == /?* && "$dir" != *$'\n'* && "$dir" != *//* && "/$dir/" != */./* && "/$dir/" != */../* ]] \
    || usage "--dir '$dir' must be an absolute folder other than /, without empty, . or .. parts"
  [[ "$channel" =~ ^(stable|staging)$ ]] || usage "--channel is stable or staging"
  local channel_given="$channel"
  [[ "$updater" =~ ^(|yes|no)$ ]] || usage "--updater is yes or no"
  [[ "$gpu" =~ ^(auto|intel|nvidia|none)$ ]] || usage "--gpu is auto, intel, nvidia or none"
  if [ "$version" = latest ]; then
    [ "$channel" = stable ] || usage "a staging build is never latest: name it with --version X.Y.Z-staging.N"
  else
    [[ "$version" =~ ^${semver}$ ]] || usage "--version '$version' is not X.Y.Z, X.Y.Z-staging.N or latest"
    if [[ "$version" == *-* ]]; then channel=staging
    else
      [ "$channel_given" = stable ] || usage "$version is not a staging build: one is named X.Y.Z-staging.N; leave --channel out for a release"
    fi
  fi
  if [ -n "$address" ]; then valid_ipv4 "$address" || usage "--address '$address' is not an IPv4 address"; fi
}

valid_ipv4() {
  local o
  [[ "$1" =~ ^([0-9]{1,3})\.([0-9]{1,3})\.([0-9]{1,3})\.([0-9]{1,3})$ ]] || return 1
  for o in "${BASH_REMATCH[@]:1}"; do [ "$((10#$o))" -le 255 ] || return 1; done
}

# The private ranges (RFC 1918), by number: the server's own CA puts only these in its certificate.
is_private() {
  local a b
  IFS=. read -r a b _ _ <<<"$1"
  [ "$a" -eq 10 ] || { [ "$a" -eq 172 ] && [ "$b" -ge 16 ] && [ "$b" -le 31 ]; } || { [ "$a" -eq 192 ] && [ "$b" -eq 168 ]; }
}

check_platform() {
  local kernel machine
  kernel="$(uname -s)"
  [ "$kernel" = Linux ] || { echo "install.sh: Bullseye runs on Linux; this is $kernel" >&2; exit 2; }
  machine="$(uname -m)"
  case "$machine" in
    x86_64 | amd64) arch=amd64 ;;
    aarch64 | arm64) arch=arm64; say "Note: each release's arm64 image is checked to start on an arm64 machine, but Bullseye is not tested on ARM servers yet." ;;
    *) echo "install.sh: Bullseye's image is for amd64 (x86_64) and arm64; this machine is $machine" >&2; exit 2 ;;
  esac
  local tool
  for tool in curl sha256sum docker awk sed mktemp; do
    command -v "$tool" >/dev/null 2>&1 || die "$tool is not installed; install it (Docker: https://docs.docker.com/engine/install/) and run this again"
  done
}

# An install in the folder is left as it is: a rerun says how to update and exits 0. A folder with other files is refused.
check_existing_dir() {
  local installed="" as
  if [ -f "$dir/.env" ]; then
    # Installed through sudo, .env is root's alone: this user may not read it, and the commands then need sudo.
    as="$(as_user)"
    if [ -r "$dir/.env" ]; then
      installed="$( { sed -n 's/^BULLSEYE_VERSION=\([0-9A-Za-z.+-]*\)[[:space:]]*$/\1/p' "$dir/.env" 2>/dev/null || true; } | head -n 1)"
    else as="sudo "; fi
    say "Bullseye ${installed:-(its version is in .env)} is already installed in $dir; nothing was changed."
    say "To update, set BULLSEYE_VERSION in $dir/.env to the new release, then run there:"
    say "  ${as}docker compose pull && ${as}docker compose up --detach"
    say "The Updating page says more: https://github.com/$repo/blob/main/docs/src/content/docs/updating.md"
    exit 0
  fi
  if [ -e "$dir" ]; then
    [ -d "$dir" ] || die "$dir exists and is not a folder; choose another with --dir"
    [ -z "$(ls -A -- "$dir")" ] || die "$dir is not empty and has no .env; choose an empty folder with --dir. Nothing was changed"
  fi
}

check_docker() {
  if ! docker info >/dev/null 2>&1; then
    if [ "$(id -u)" -ne 0 ]; then
      die "this user cannot reach the Docker daemon. Run the script with sudo, or as a user in the docker group"
    fi
    die "the Docker daemon does not answer; start it (systemctl start docker) and run this again"
  fi
  local v major minor
  v="$(docker compose version --short 2>/dev/null)" || die "Docker Compose is not installed (the docker compose plugin, 2.17 or newer)"
  v="${v#v}"; major="${v%%.*}"; minor="${v#*.}"; minor="${minor%%.*}"
  [[ "$major" =~ ^[0-9]+$ && "$minor" =~ ^[0-9]+$ ]] || die "Docker Compose reports version '$v', which this script cannot read"
  (( major > 2 || (major == 2 && minor >= 17) )) || die "Docker Compose $v is too old; this script needs 2.17 or newer"
  # The compose file names its project bullseye, so a second folder would share the first one's volumes and containers.
  local volume
  for volume in bullseye_data bullseye_recordings; do
    if docker volume inspect "$volume" >/dev/null 2>&1; then
      die "this server already has Bullseye's volume $volume (an install in another folder). Update that install instead; nothing was changed"
    fi
  done
  if [ -n "$(docker ps -a -q --filter label=com.docker.compose.project=bullseye 2>/dev/null)" ]; then
    die "this server already runs a bullseye compose project (docker ps -a). Update that install instead; nothing was changed"
  fi
}

# Questions come from the terminal: under curl | bash, standard input is this script.
open_terminal() {
  [ "$assume_yes" -eq 0 ] || return 0
  local tty="$root/dev/tty"
  if ! { true <"$tty"; } 2>/dev/null; then
    echo "install.sh: no terminal to ask on; run it again with --yes to take the defaults (see --help)" >&2
    exit 2
  fi
  exec 3<"$tty"
}

ask() { # ask <question> -> the answer, empty for Enter (and with --yes); the question goes to standard error
  local answer=""
  if [ "$assume_yes" -eq 0 ]; then
    printf '%s ' "$1" >&2
    IFS= read -r answer <&3 || answer=""
  fi
  printf '%s' "$answer"
}

fetch() { # fetch <url> <file>
  curl --fail --silent --show-error --location --proto '=https' --proto-redir '=https' --tlsv1.2 --retry 2 \
    --output "$2" "$1"
}

resolve_version() {
  [ "$version" = latest ] || return 0
  local url
  url="$(curl --fail --silent --show-error --location --proto '=https' --proto-redir '=https' --tlsv1.2 --retry 2 \
    --output /dev/null --write-out '%{url_effective}' "https://github.com/$repo/releases/latest")" || url=""
  # GitHub's latest is the newest stable release; with only staging builds published it has none (or GitHub did not answer).
  local none="found no stable release on GitHub (none is published yet, or GitHub could not be reached). A staging build is never latest: install one by its name, --version X.Y.Z-staging.N; nothing was written"
  [[ "$url" =~ ^https://github\.com/${repo}/releases/tag/v((0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*))$ ]] || die "$none"
  version="${BASH_REMATCH[1]}"
  say "The newest stable release is $version."
}

# One string or number field of release.json, as make-release-json.sh writes it: one key per line. Exactly one match or none.
json_field() { # json_field <key> <file>
  local values
  values="$(sed -n "s/^[[:space:]]*\"$1\":[[:space:]]*\"\{0,1\}\([^\",]*\)\"\{0,1\},\{0,1\}[[:space:]]*\$/\1/p" "$2" | tr -d '\r')"
  [ "$(printf '%s' "$values" | grep -c '')" -eq 1 ] && printf '%s' "$values"
}

# The release's files, into a folder of their own, each checked against SHA256SUMS before anything reads it.
download_release() {
  local base="https://github.com/$repo/releases/download/v$version" name lines
  tmp="$(mktemp -d)"
  say "Downloading release $version from github.com/$repo ..."
  fetch "$base/SHA256SUMS" "$tmp/SHA256SUMS" || die "could not download SHA256SUMS of release $version (is $version released?)"
  verify_checksums_signature "$base"
  tr -d '\r' <"$tmp/SHA256SUMS" >"$tmp/sums"
  : >"$tmp/check"
  for name in release.json docker-compose.yml env.example; do
    fetch "$base/$name" "$tmp/$name" || die "could not download $name of release $version"
    lines="$(awk -v n="$name" '$1 ~ /^[0-9a-f]{64}$/ && ($2 == n || $2 == "*" n)' "$tmp/sums")"
    [ "$(printf '%s' "$lines" | grep -c '')" -eq 1 ] || die "SHA256SUMS of release $version has no single line for $name; nothing was written"
    printf '%s\n' "$lines" >>"$tmp/check"
  done
  (cd "$tmp" && sha256sum -c check >/dev/null 2>&1) \
    || die "a file of release $version does not match its checksum in SHA256SUMS; nothing was written"
  say "Checksums match (SHA256SUMS)."
}

# The checked files must be the release asked for, with the compose contract this script writes.
check_release() {
  local got contract
  got="$(json_field version "$tmp/release.json")" || die "release.json has no version; nothing was written"
  [ "$got" = "$version" ] || die "release.json is for $got, not $version; nothing was written"
  got="$(json_field channel "$tmp/release.json")" || got=""
  if [[ "$version" == *-* ]]; then [ "$got" = staging ] || die "release.json says channel '$got' for a prerelease"
  else [ "$got" = stable ] || die "release.json says channel '$got' for a release"; fi
  got="$(json_field compose "$tmp/release.json")" || got=""
  contract="$(sed -n 's/^x-bullseye-compose:[[:space:]]*\([0-9]*\)[[:space:]]*$/\1/p' "$tmp/docker-compose.yml" | tr -d '\r')"
  if [ "$got" != "$compose_contract" ] || [ "$contract" != "$compose_contract" ]; then
    die "release $version has compose contract ${got:-?} (its compose file ${contract:-?}); this script writes contract $compose_contract. Follow the release's notes instead; nothing was written"
  fi
  got="$(json_field image "$tmp/release.json")" || got=""
  [ "$got" = "$image_repo" ] || die "release.json names the image '$got', not $image_repo; nothing was written"
  grep -qF "$image_repo:\${BULLSEYE_VERSION" "$tmp/docker-compose.yml" || die "the compose file does not run $image_repo; nothing was written"
  image_digest="$(json_field digest "$tmp/release.json")" || image_digest=""
  [[ "$image_digest" =~ ^sha256:[0-9a-f]{64}$ ]] || die "release.json has no image digest; nothing was written"
  [ "$(grep -c '^BULLSEYE_VERSION=' "$tmp/env.example")" -eq 1 ] && grep -qx "BULLSEYE_VERSION=$version" <(tr -d '\r' <"$tmp/env.example") \
    || die "env.example of release $version does not set BULLSEYE_VERSION=$version; nothing was written"
  # The updater needs its service in the compose file and its image in the release (updaterDigest; null before it existed).
  updater_digest="$(json_field updaterDigest "$tmp/release.json")" || updater_digest=""
  if grep -qE "$updater_profile" "$tmp/docker-compose.yml" && [[ "$updater_digest" =~ ^sha256:[0-9a-f]{64}$ ]]; then updater_supported=1; fi
}

confirm_version() {
  local answer
  answer="$(ask "Install Bullseye $version into $dir? [Y/n]")"
  [[ "$answer" =~ ^([Yy]([Ee][Ss])?)?$ ]] || die "not installed; nothing was written"
}

# Signatures (cosign, keyless): the release workflow, publish.yml run on a version tag of this repository, signs the image and,
# SHA256SUMS (its bundle is the asset SHA256SUMS.sigstore.json), for every release from FIRST_SIGNED_VERSION on. Such a release
# must have its bundle and its signatures must verify: a missing bundle, a failed fetch of it or a failed check stops the
# install, so deleting the bundle never turns a signed release into an unsigned one. Only an earlier release, made while the
# repository was private, may be unsigned, and only when GitHub answers that the bundle is not there (404); the script says
# so, and the checksums then show only that the files are the ones SHA256SUMS lists, not who made them.
signer=(--certificate-oidc-issuer https://token.actions.githubusercontent.com
  --certificate-identity-regexp "^https://github\\.com/${repo//./\\.}/\\.github/workflows/publish\\.yml@refs/tags/v")

# Whether a version must be signed: its base X.Y.Z, the prerelease ignored, at or above FIRST_SIGNED_VERSION. So 0.1.0-rc.1
# and 0.1.0-staging.2 must be signed as 0.1.0 is: every tag of the public repository is.
signed_from() { # signed_from <version>
  local a b i
  IFS=. read -r -a a <<<"${1%%-*}"
  IFS=. read -r -a b <<<"$FIRST_SIGNED_VERSION"
  for i in 0 1 2; do
    if [ "$((10#${a[$i]}))" -ne "$((10#${b[$i]}))" ]; then [ "$((10#${a[$i]}))" -gt "$((10#${b[$i]}))" ]; return; fi
  done
}

verify_checksums_signature() { # verify_checksums_signature <release download url>
  if [ "$skip_signature" -eq 1 ]; then
    say "Signatures are not checked (--skip-signature-check): neither SHA256SUMS's nor the image's."
    {
      echo "################################################################################"
      echo "# WARNING: TAMPER PROTECTION IS OFF (--skip-signature-check)."
      echo "# The release's files and its image are NOT VERIFIED as this repository's own:"
      echo "# anyone able to change the release could have changed SHA256SUMS, the files and"
      echo "# the image it names. Use this only if you cannot install cosign."
      echo "################################################################################"
    } >&2
    return 0
  fi
  local code
  # The HTTP status, not curl's --fail, so that "not there" (404) is told apart from a download that failed.
  code="$(curl --silent --show-error --location --proto '=https' --proto-redir '=https' --tlsv1.2 --retry 2 \
    --output "$tmp/SHA256SUMS.sigstore.json" --write-out '%{http_code}' "$1/SHA256SUMS.sigstore.json" 2>/dev/null)" || code="failed"
  if signed_from "$version"; then
    # From the first public release on, every release is signed: without its bundle it is not trusted, whatever the reason.
    [ "$code" = 200 ] || die "release $version must be signed (every release from $FIRST_SIGNED_VERSION on is), and its signature SHA256SUMS.sigstore.json could not be fetched (answer: $code). Its files are not trusted. Nothing was written"
  else
    if [ "$code" = 404 ]; then
      say "Release $version is not signed: releases published while the repository was private have no signatures. Its files are checked against its SHA256SUMS alone, which shows they are the files the release lists, not who made them."
      return 0
    fi
    [ "$code" = 200 ] || die "the signature of release $version, SHA256SUMS.sigstore.json, could not be fetched (answer: $code); try again. Nothing was written"
  fi
  signed=1
  command -v cosign >/dev/null 2>&1 \
    || die "release $version is signed, and checking its signature needs cosign: install cosign (https://docs.sigstore.dev/cosign/system_config/installation/) and run this again. Nothing was written"
  cosign verify-blob --bundle "$tmp/SHA256SUMS.sigstore.json" "${signer[@]}" "$tmp/SHA256SUMS" >/dev/null 2>&1 \
    || die "the signature of release $version's SHA256SUMS did not verify: its files are not the ones this repository's release workflow published. Nothing was written"
  say "SHA256SUMS is signed by this repository's release workflow (cosign)."
}

check_signature() {
  [ "$signed" -eq 1 ] || return 0
  cosign verify "${signer[@]}" "$image_repo@$image_digest" >/dev/null 2>&1 \
    || die "the image's signature did not verify ($image_repo@$image_digest): it is not the image this repository's release workflow published. Nothing was written"
  say "The image's signature verified (cosign)."
}

# The image, pulled by the release's tag, must be the release's digest; compose then starts this one and pulls nothing.
pull_image() {
  local tag="$version${variant:+-$variant}"
  say "Pulling $image_repo:$tag ..."
  docker pull "$image_repo:$tag" >/dev/null || die "could not pull $image_repo:$tag; nothing was written"
  docker image inspect --format '{{range .RepoDigests}}{{println .}}{{end}}' "$image_repo:$tag" | grep -qx "$image_repo@$image_digest" \
    || die "the image pulled for $tag is not the release's digest $image_digest; nothing was written or started"
  say "The image is the release's ($image_digest)."
}

# The updater's image, when it is turned on: compose starts it with --pull never too. Its signature (a signed release) and its digest
# must be the release's, as the image's are.
pull_updater() {
  [ "$updater" = yes ] || return 0
  local ref="$image_repo-updater"
  if [ "$signed" -eq 1 ]; then
    cosign verify "${signer[@]}" "$ref@$updater_digest" >/dev/null 2>&1 \
      || die "the updater image's signature did not verify ($ref@$updater_digest): it is not the image this repository's release workflow published. Nothing was written"
  fi
  say "Pulling $ref:$version ..."
  docker pull "$ref:$version" >/dev/null || die "could not pull $ref:$version; nothing was written"
  docker image inspect --format '{{range .RepoDigests}}{{println .}}{{end}}' "$ref:$version" | grep -qx "$ref@$updater_digest" \
    || die "the updater image pulled for $version is not the release's digest $updater_digest; nothing was written or started"
  say "The updater image is the release's ($updater_digest)."
}

detect_timezone() {
  local found=""
  if [ -r "$root/etc/timezone" ]; then found="$(head -n 1 "$root/etc/timezone" | tr -d ' \r')"; fi
  if [ -z "$found" ] && command -v timedatectl >/dev/null 2>&1; then found="$(timedatectl show --property=Timezone --value 2>/dev/null || true)"; fi
  if [ -z "$found" ] && [ -L "$root/etc/localtime" ]; then found="$(readlink "$root/etc/localtime" | sed -n 's|.*/zoneinfo/||p')"; fi
  if [[ "$found" =~ ^[A-Za-z0-9_+-]+(/[A-Za-z0-9_+-]+)*$ ]]; then tz="$found"; fi
  say "Time zone: $tz (TZ in .env)."
}

# The private IPv4 of the default route, for the server's own certificate; the user confirms or types another.
choose_address() {
  local found="" dev answer tries=0
  if [ -z "$address" ] && command -v ip >/dev/null 2>&1; then
    dev="$(ip -4 route show default 2>/dev/null | awk '{ for (i = 1; i < NF; i++) if ($i == "dev") { print $(i + 1); exit } }')"
    if [ -n "$dev" ]; then
      found="$(ip -4 -o addr show dev "$dev" scope global 2>/dev/null | awk '{ for (i = 1; i < NF; i++) if ($i == "inet") { sub(/\/.*/, "", $(i + 1)); print $(i + 1); exit } }')"
    fi
    if [ -n "$found" ] && { ! valid_ipv4 "$found" || ! is_private "$found"; }; then found=""; fi
  fi
  if [ -n "$address" ]; then
    is_private "$address" || say "$address is not a private address: the server's own certificate leaves it out."
    return 0
  fi
  while :; do
    if [ -n "$found" ]; then answer="$(ask "This server's LAN address, for its HTTPS certificate [$found]:")"
    else
      [ "$assume_yes" -eq 1 ] || say "No private IPv4 address found on the default route."
      answer="$(ask "This server's LAN address, for its HTTPS certificate (Enter to leave it out):")"
    fi
    [ -n "$answer" ] || { address="$found"; break; }
    if valid_ipv4 "$answer"; then address="$answer"; break; fi
    tries=$((tries + 1)); [ "$tries" -lt 3 ] || usage "'$answer' is not an IPv4 address"
    say "'$answer' is not an IPv4 address."
  done
  if [ -n "$address" ] && ! is_private "$address"; then
    say "$address is not a private address: the server's own certificate leaves it out."
  fi
  if [ -z "$address" ]; then
    say "No private IPv4 address found on the default route: BULLSEYE_CERT_ADDRESSES is left out of .env; set it there if phones open Bullseye by its address."
  fi
}

choose_updater() {
  local answer
  if [ "$updater_supported" -eq 0 ]; then
    if [ "$updater" = yes ]; then say "Release $version has no updater yet: updates are the manual steps on the Updating page."; fi
    updater=no; return 0
  fi
  if [ -z "$updater" ]; then
    say "The updater installs new releases when you ask or on a schedule. To do that it holds the Docker socket, which gives it full control of Docker on this server."
    answer="$(ask "Turn on the updater? [y/N]")"
    if [[ "$answer" =~ ^[Yy]([Ee][Ss])?$ ]]; then updater=yes; else updater=no; fi
  elif [ "$updater" = yes ]; then
    say "The updater is turned on. It holds the Docker socket, which gives it full control of Docker on this server."
  fi
}

# The compose file as released, then .env from the release's template; .env last, as its presence means "installed". Neither
# overwrites a file: noclobber fails the write instead.
write_install() {
  mkdir -p -- "$dir" || die "could not make $dir; run with sudo, or choose a folder you can write with --dir"
  [ -z "$(ls -A -- "$dir")" ] || die "$dir is no longer empty; nothing was written"
  (set -o noclobber; cat -- "$tmp/docker-compose.yml" >"$dir/docker-compose.yml") || die "could not write $dir/docker-compose.yml"
  (
    umask 077
    set -o noclobber
    tr -d '\r' <"$tmp/env.example" | awk -v tz="$tz" -v addr="$address" '
      /^TZ=/ { print "TZ=" tz; tz_done = 1; next }
      /^#? ?BULLSEYE_CERT_ADDRESSES=/ && addr != "" && !addr_done { print "BULLSEYE_CERT_ADDRESSES=" addr; addr_done = 1; next }
      /^BULLSEYE_ADMIN_PASSWORD=/ { print "BULLSEYE_ADMIN_PASSWORD="; next }
      /^BULLSEYE_SETUP_CODE=/ { next }
      { print }
      END {
        if (!tz_done) print "TZ=" tz
        if (addr != "" && !addr_done) print "BULLSEYE_CERT_ADDRESSES=" addr
      }' >"$dir/.env"
  ) || die "could not write $dir/.env"
  if [ "$updater" = yes ]; then
    printf '%s\n' "# The updater (it holds the Docker socket). Remove this line to turn it off." "COMPOSE_PROFILES=updater" >>"$dir/.env"
  fi
  if [ -n "$variant" ]; then
    printf '%s\n' "# The GPU image (its block in docker-compose.yml is turned on). Remove this line and that block for the CPU image." \
      "BULLSEYE_VARIANT=$variant" >>"$dir/.env"
    enable_gpu_block
  fi
  chmod 600 "$dir/.env"
  say "Wrote $dir/docker-compose.yml and $dir/.env (BULLSEYE_VERSION=$version${variant:+, BULLSEYE_VARIANT=$variant})."
}

# The GPU that runs detection, chosen before anything is pulled: the release's image of its kind (BULLSEYE_VARIANT), by that
# image's own digest in release.json (openvinoDigest, cudaDigest). An Intel GPU is a render node whose PCI vendor is Intel (sysfs);
# its node's group is passed in with it. An NVIDIA GPU is one nvidia-smi lists (or, under WSL 2, /dev/dxg with the NVIDIA
# driver's libcuda), offered only when Docker can pass it in: the NVIDIA runtime (the NVIDIA Container Toolkit), or Docker
# Desktop under WSL 2. Anything else stays on the CPU.
intel_render_node() { # the first Intel render node with its /dev node, or nothing
  local node
  for node in "$root"/sys/class/drm/renderD*; do
    [ -f "$node/device/vendor" ] && [ -e "$root/dev/dri/${node##*/}" ] || continue
    [ "$(tr -d '[:space:]' <"$node/device/vendor" | tr '[:upper:]' '[:lower:]')" = 0x8086 ] && { printf '%s' "$root/dev/dri/${node##*/}"; return 0; }
  done
  return 1
}
# Under WSL 2 (Docker Desktop on Windows) the GPU is /dev/dxg, any vendor's, with the Windows NVIDIA driver's libraries in
# /usr/lib/wsl/lib when it is NVIDIA's; nvidia-smi is there too but often not on the PATH.
wsl_nvidia() { [ -e "$root/dev/dxg" ] && [ -e "$root/usr/lib/wsl/lib/libcuda.so.1" ]; }
nvidia_gpu() { { command -v nvidia-smi >/dev/null 2>&1 && nvidia-smi -L >/dev/null 2>&1; } || wsl_nvidia; }
# Docker Desktop passes an NVIDIA GPU in under WSL 2 itself, with or without an "nvidia" runtime listed.
nvidia_runtime() {
  docker info --format '{{json .Runtimes}}' 2>/dev/null | grep -q '"nvidia"' \
    || { wsl_nvidia && docker info --format '{{.OperatingSystem}}' 2>/dev/null | grep -q 'Docker Desktop'; }
}
# The toolkit installed but Docker not told about it (nvidia-ctk runtime configure was never run): the commands that fix it.
toolkit_installed() { command -v nvidia-ctk >/dev/null 2>&1 || command -v nvidia-container-runtime >/dev/null 2>&1; }
toolkit_fix="sudo nvidia-ctk runtime configure --runtime=docker && sudo systemctl restart docker"

choose_gpu() {
  local node="" answer want="" digest
  [ "$gpu" != none ] || return 0
  if [ "$arch" != amd64 ]; then
    [ "$gpu" = auto ] || die "the GPU images are for amd64 only; this machine is $arch. Run without --gpu; nothing was written"
    return 0
  fi
  if [ "$gpu" = nvidia ] || { [ "$gpu" = auto ] && nvidia_gpu; }; then
    nvidia_gpu || die "--gpu nvidia: nvidia-smi lists no NVIDIA GPU (is the NVIDIA driver installed?); nothing was written"
    if nvidia_runtime; then
      want=cuda
    elif toolkit_installed; then
      # Installed but not configured: Docker restarts when it is, which stops every container, so it is the user's to run.
      [ "$gpu" != nvidia ] || die "--gpu nvidia: the NVIDIA Container Toolkit is installed, but Docker does not use it yet. Run: $toolkit_fix, then run this again; nothing was written"
      say "NVIDIA GPU found and the NVIDIA Container Toolkit installed, but Docker does not use it yet, so the GPU cannot be passed in."
      say "To use the GPU, run: $toolkit_fix, then run this script again. Installing the CPU image for now."
    elif [ "$gpu" = nvidia ]; then
      die "--gpu nvidia: Docker has no NVIDIA runtime. Install the NVIDIA Container Toolkit (https://docs.nvidia.com/datacenter/cloud-native/container-toolkit/latest/install-guide.html) and run this again; nothing was written"
    else
      say "NVIDIA GPU found, but Docker has no NVIDIA runtime (the NVIDIA Container Toolkit), so it cannot be passed in. The Hardware page says how to add it later."
    fi
  fi
  if [ -z "$want" ] && [ "$gpu" != nvidia ]; then
    if node="$(intel_render_node)"; then want=openvino
    elif [ "$gpu" = intel ]; then die "--gpu intel: no Intel GPU render node (/dev/dri/renderD*) on this server; nothing was written"
    elif compgen -G "$root/dev/dri/renderD*" >/dev/null; then
      say "A GPU that is neither Intel's nor NVIDIA's was found (/dev/dri); Bullseye has no image for it, so detection runs on the CPU."
    fi
  fi
  [ -n "$want" ] || return 0
  digest="$(json_field "${want}Digest" "$tmp/release.json")" || digest=""
  if ! [[ "$digest" =~ ^sha256:[0-9a-f]{64}$ ]]; then
    [ "$gpu" = auto ] || die "release $version has no -$want image; install without --gpu; nothing was written"
    say "Release $version has no -$want image: detection runs on the CPU."
    return 0
  fi
  if [ "$gpu" = auto ]; then
    if [ "$want" = cuda ]; then
      answer="$(ask "NVIDIA GPU found. Run detection on it (the -cuda image, about 3 GB larger)? [Y/n]")"
    else
      answer="$(ask "Intel GPU found. Run detection on it (the -openvino image)? [Y/n]")"
    fi
    [[ "$answer" =~ ^([Yy]([Ee][Ss])?)?$ ]] || return 0
  fi
  variant="$want" image_digest="$digest"
  if [ "$want" = openvino ]; then
    render_gid="$(stat -c %g "$node")" && [[ "$render_gid" =~ ^[0-9]+$ ]] || die "could not read the group of $node; nothing was written"
    say "Detection will run on the Intel GPU, with the -openvino image."
  else
    say "Detection will run on the NVIDIA GPU, with the -cuda image."
  fi
}

# The compose file's block for the chosen GPU, turned on in the installed copy: the lines between "# >>> <name>" and
# "# <<< <name>" lose their "# ", and an Intel GPU's RENDER_GID becomes its node's group. The updater changes only .env, so the
# block stays on through updates.
enable_gpu_block() {
  local name tmpfile
  case "$variant" in openvino) name="Intel GPU" ;; cuda) name="NVIDIA GPU" ;; *) return 0 ;; esac
  tmpfile="$(mktemp "$dir/.compose.XXXXXX")" || die "could not write $dir"
  awk -v name="$name" -v gid="$render_gid" '
    index($0, "# >>> " name) { inside = 1; found = 1; print; next }
    index($0, "# <<< " name) { inside = 0; print; next }
    inside && /^[[:space:]]*# / { sub(/# /, ""); gsub(/RENDER_GID/, gid) }
    { print }
    END { if (!found) exit 3 }' "$dir/docker-compose.yml" >"$tmpfile" \
    || { rm -f -- "$tmpfile"; die "the release's compose file has no block for the $name; nothing was started. The files are in $dir"; }
  # Written over in place, so the file keeps its mode.
  cat -- "$tmpfile" >"$dir/docker-compose.yml" && rm -f -- "$tmpfile" || die "could not write $dir/docker-compose.yml"
}

# Started from the folder alone: variables of this shell never change which image or profile runs.
start() {
  env -u BULLSEYE_IMAGE -u BULLSEYE_VERSION -u BULLSEYE_VARIANT -u COMPOSE_PROFILES -u COMPOSE_FILE -u COMPOSE_PROJECT_NAME -u COMPOSE_ENV_FILES \
    docker compose --project-directory "$dir" --file "$dir/docker-compose.yml" up --detach --pull never \
    || die "docker compose up failed. The files are in $dir: fix the error above, then run $(as_user)docker compose up --detach there"
  say ""
  local where="$address"
  [ -n "$where" ] || where="<this server's address>"
  say "Bullseye $version is starting. Open https://$where/ in a minute."
  say "The browser warns about the certificate: Bullseye made it itself (the Installation page says how to trust it)."
  say "The first page asks for a setup code. Read it with:"
  say "  cd \"$dir\" && $(as_user)docker compose logs bullseye | grep -i \"setup code\""
}

main() {
  parse_args "$@"
  trap cleanup EXIT
  check_platform
  check_existing_dir
  check_docker
  open_terminal
  resolve_version
  download_release
  check_release
  choose_gpu
  confirm_version
  check_signature
  pull_image
  detect_timezone
  choose_address
  choose_updater
  pull_updater
  write_install
  start
}

# In braces, so a download cut anywhere in this line is a syntax error and runs nothing.
{ main "$@"; }
