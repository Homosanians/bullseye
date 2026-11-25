#!/usr/bin/env bash
# Installs Bullseye on one Linux server with Docker: the compose file and .env of one release, checked, in a folder of their
# own, then starts it. The Installation page (docs/docs/installation.md) has the one-liner and the "download, read, run" way.
#
#   install.sh [--dir /opt/bullseye] [--version X.Y.Z|latest] [--channel stable|beta] [--updater yes|no] [--address A]
#              [--skip-signature-check] [--yes]
#
# - --version: the release to install; latest (the default) is the newest stable release. .env always gets the exact version,
#   never latest, so an update is a change you make. A beta is never latest: install one by its name, --version X.Y.Z-beta.N
#   (or -rc.N); --channel beta is then implied.
# - --updater: turn on the updater (it holds the Docker socket); asked, default no. Only for a release that has it.
# - --address: this server's LAN address for its own HTTPS certificate; by default the private IPv4 of the default route.
# - --yes: ask nothing and take the defaults. Questions are read from the terminal, never from standard input, which is this
#   script itself under curl | bash; with no terminal, --yes is needed.
#
# What it checks before it writes anything: Linux on amd64 or arm64; root, or a user who reaches the Docker daemon; Docker
# Compose 2.17 or newer; no Bullseye on this server yet (the folder, its volumes, its containers); the release's files against
# its SHA256SUMS, and that they name the version asked for and compose contract 1; the image's signature when cosign is
# installed; and that the image pulled is the release's digest. An existing install is never changed: a rerun says how to
# update and exits 0. Nothing in the release's files is run; values are read from them with strict patterns.
#
# Exit codes: 0 = installed, or already installed; 1 = a check failed (nothing written unless the message says so);
# 2 = an argument, the machine or the terminal is not one this script supports.
#
# BULLSEYE_INSTALL_ROOT is for its tests (deploy/install.test.sh): a fake root for /etc/timezone, /dev/dri and /dev/tty.
set -euo pipefail

repo="Homosanians/bullseye"
image_repo="ghcr.io/homosanians/bullseye"
compose_contract=1
# An uncommented service line "profiles: [updater]", quoted or not: the release has the updater. deploy/install.test.sh holds
# the repository's compose file to this pattern.
updater_profile='^[[:space:]]+profiles:[[:space:]]*\[[[:space:]]*["'\'']?updater["'\'']?[[:space:]]*\]'
semver='(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(-[0-9A-Za-z-]+(\.[0-9A-Za-z-]+)*)?'

root="${BULLSEYE_INSTALL_ROOT:-}"
dir="/opt/bullseye" version="latest" channel="stable" updater="" address="" assume_yes=0 skip_signature=0
tmp="" image_digest="" tz="UTC" updater_supported=0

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
      -h | --help) sed -n '2,/^set -euo/p' "$0" 2>/dev/null | sed '$d'; exit 0 ;;
    esac
    [ $# -ge 2 ] || usage "$1 needs a value"
    case "$1" in
      --dir) dir="$2" ;;
      --version) version="${2#v}" ;;
      --channel) channel="$2" ;;
      --updater) updater="$2" ;;
      --address) address="$2" ;;
      *) usage "unknown argument $1" ;;
    esac
    shift 2
  done
  [[ "$dir" == /* && "$dir" != / && "$dir" != *$'\n'* ]] || usage "--dir must be an absolute folder other than /"
  dir="${dir%/}"
  [[ "$channel" =~ ^(stable|beta)$ ]] || usage "--channel is stable or beta"
  [[ "$updater" =~ ^(|yes|no)$ ]] || usage "--updater is yes or no"
  if [ "$version" = latest ]; then
    [ "$channel" = stable ] || usage "a beta is never latest: name it with --version X.Y.Z-beta.N"
  else
    [[ "$version" =~ ^${semver}$ ]] || usage "--version '$version' is not X.Y.Z, X.Y.Z-beta.N or latest"
    if [[ "$version" == *-* ]]; then channel=beta; fi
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
    x86_64 | amd64) ;;
    aarch64 | arm64) say "Note: the arm64 image is built and started under emulation, but not tested on ARM hardware yet." ;;
    *) echo "install.sh: Bullseye's image is for amd64 (x86_64) and arm64; this machine is $machine" >&2; exit 2 ;;
  esac
  local tool
  for tool in curl sha256sum docker awk sed mktemp; do
    command -v "$tool" >/dev/null 2>&1 || die "$tool is not installed; install it (Docker: https://docs.docker.com/engine/install/) and run this again"
  done
}

# An install in the folder is left as it is: a rerun says how to update and exits 0. A folder with other files is refused.
check_existing_dir() {
  local installed
  if [ -f "$dir/.env" ]; then
    installed="$(sed -n 's/^BULLSEYE_VERSION=\([0-9A-Za-z.+-]*\)[[:space:]]*$/\1/p' "$dir/.env" | head -n 1)"
    say "Bullseye ${installed:-(version not set)} is already installed in $dir; nothing was changed."
    say "To update, set BULLSEYE_VERSION in $dir/.env to the new release, then run there:"
    say "  $(as_user)docker compose pull && $(as_user)docker compose up --detach"
    say "The Updating page says more: https://github.com/$repo/blob/main/docs/docs/updating.md"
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
  # GitHub's latest is the newest stable release; with only betas published it has none (or GitHub did not answer).
  local none="found no stable release on GitHub (none is published yet, or GitHub could not be reached). A beta is never latest: install one by its name, --version X.Y.Z-beta.N; nothing was written"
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
  if [[ "$version" == *-* ]]; then [ "$got" = beta ] || die "release.json says channel '$got' for a prerelease"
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
  if grep -qE "$updater_profile" "$tmp/docker-compose.yml"; then updater_supported=1; fi
}

confirm_version() {
  local answer
  answer="$(ask "Install Bullseye $version into $dir? [Y/n]")"
  [[ "$answer" =~ ^([Yy]([Ee][Ss])?)?$ ]] || die "not installed; nothing was written"
}

# cosign checks that the image was built by this repository's release workflow from a version tag. Images published while the
# repository was private are not signed, so without cosign, or when asked to skip, the script says so and goes on.
check_signature() {
  local cmd=(cosign verify --certificate-oidc-issuer https://token.actions.githubusercontent.com
    --certificate-identity-regexp "^https://github\\.com/${repo//./\\.}/\\.github/workflows/publish\\.yml@refs/tags/v" "$image_repo@$image_digest")
  if [ "$skip_signature" -eq 1 ]; then
    say "The image's signature is not checked (--skip-signature-check)."
    return 0
  fi
  if ! command -v cosign >/dev/null 2>&1; then
    say "The image's signature is not checked: cosign is not installed. To check it yourself:"
    say "  ${cmd[*]}"
    return 0
  fi
  if "${cmd[@]}" >/dev/null 2>&1; then
    say "The image's signature verified (cosign)."
  else
    die "the image's signature did not verify (${cmd[*]}). Releases published while the repository was private are not signed; to install without the check, run again with --skip-signature-check. Nothing was written"
  fi
}

# The image, pulled by the release's tag, must be the release's digest; compose then starts this one and pulls nothing.
pull_image() {
  say "Pulling $image_repo:$version ..."
  docker pull "$image_repo:$version" >/dev/null || die "could not pull $image_repo:$version; nothing was written"
  docker image inspect --format '{{range .RepoDigests}}{{println .}}{{end}}' "$image_repo:$version" | grep -qx "$image_repo@$image_digest" \
    || die "the image pulled for $version is not the release's digest $image_digest; nothing was written or started"
  say "The image is the release's ($image_digest)."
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
  chmod 600 "$dir/.env"
  say "Wrote $dir/docker-compose.yml and $dir/.env (BULLSEYE_VERSION=$version)."
}

# What the server has, written nowhere: this version runs detection on the CPU.
report_accelerators() {
  if compgen -G "$root/dev/dri/renderD*" >/dev/null; then
    say "Intel/AMD GPU found (/dev/dri); this version uses the CPU, and the GPU is left alone."
  fi
  if command -v nvidia-smi >/dev/null 2>&1 && nvidia-smi -L >/dev/null 2>&1; then
    say "NVIDIA GPU found; this version uses the CPU, and the GPU is left alone."
  fi
}

# Started from the folder alone: variables of this shell never change which image or profile runs.
start() {
  env -u BULLSEYE_IMAGE -u BULLSEYE_VERSION -u COMPOSE_PROFILES -u COMPOSE_FILE -u COMPOSE_PROJECT_NAME -u COMPOSE_ENV_FILES \
    docker compose --project-directory "$dir" --file "$dir/docker-compose.yml" up --detach --pull never \
    || die "docker compose up failed. The files are in $dir: fix the error above, then run $(as_user)docker compose up --detach there"
  say ""
  local where="$address"
  [ -n "$where" ] || where="<this server's address>"
  say "Bullseye $version is starting. Open https://$where/ in a minute."
  say "The browser warns about the certificate: Bullseye made it itself (the Installation page says how to trust it)."
  say "The first page asks for a setup code. Read it with:"
  say "  cd $dir && $(as_user)docker compose logs bullseye | grep -i \"setup code\""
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
  confirm_version
  check_signature
  pull_image
  detect_timezone
  choose_address
  choose_updater
  write_install
  report_accelerators
  start
}

# In braces, so a download cut anywhere in this line is a syntax error and runs nothing.
{ main "$@"; }
