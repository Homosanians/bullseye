#!/usr/bin/env bash
# Builds Bullseye from this checkout and runs it on a machine on the LAN, over SSH. That machine needs
# Docker with the compose plugin, tar, gzip and bash; nothing else. This machine needs Docker to build.
#
#   bash deploy/lan.sh [update [REF]]   build REF (default HEAD, committed code only) here, send the image
#                                       and the compose files over, and (re)start the box there;
#                                       recordings, data and .env are kept
#   bash deploy/lan.sh logs [N]         the last N lines of the box's log (default 200)
#   bash deploy/lan.sh status           the container and the commit that runs
#   bash deploy/lan.sh down             stop the box (its data and recordings stay)
#   bash deploy/lan.sh info             the machine's Docker set-up, for diagnosing a failed build
#
# Where it connects, read from git-ignored files next to this script and never printed:
#   deploy/machine.secret   the machine, as host or user@host
#   deploy/key.secret       the SSH private key
# Settings from the environment:
#   BULLSEYE_LAN_USER   the user when machine.secret has none
#   BULLSEYE_LAN_PORT   the SSH port (22)
#   BULLSEYE_LAN_DIR    the directory on the machine (bullseye-lan, under the user's home)
#   BULLSEYE_LAN_SUDO=1 run docker through sudo (when the user is not in the docker group)
#   BULLSEYE_LAN_BUILD=remote  build on the machine instead. That fails inside an unprivileged
#                              Proxmox LXC, where BuildKit cannot mount its snapshots, hence the default
#
# On the first update, the machine's .env is made from .env.example with the machine's address for the
# box's certificate and no admin password: the first person to open https://<machine>:8443 makes the
# admin account. Edit that .env on the machine for anything else; updates never overwrite it.
set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
root="$(cd "$here/.." && pwd)"
fail() { echo "lan: $*" >&2; exit 1; }

[[ -f "$here/machine.secret" ]] || fail "deploy/machine.secret is missing (host or user@host)"
[[ -f "$here/key.secret" ]] || fail "deploy/key.secret is missing (the SSH private key)"

target="$(tr -d ' \t\r\n' < "$here/machine.secret")"
[[ -n "$target" ]] || fail "deploy/machine.secret is empty"
if [[ "$target" != *@* ]]; then
  [[ -n "${BULLSEYE_LAN_USER:-}" ]] || fail "deploy/machine.secret has no user: write it as user@host, or set BULLSEYE_LAN_USER"
  target="$BULLSEYE_LAN_USER@$target"
fi
host="${target#*@}"
dir="${BULLSEYE_LAN_DIR:-bullseye-lan}"
docker_cmd="docker"
[[ "${BULLSEYE_LAN_SUDO:-}" == "1" ]] && docker_cmd="sudo docker"

# OpenSSH refuses a private key that others may read. Use a private copy, removed on exit.
keydir="$(mktemp -d)"
lan_src=""  # an update's clean copy of the commit, removed on exit too, even after a failure
trap 'rm -rf "$keydir"; [[ -z "$lan_src" ]] || rm -rf "$lan_src"' EXIT
tr -d '\r' < "$here/key.secret" > "$keydir/key"
chmod 600 "$keydir/key"
if command -v icacls >/dev/null 2>&1; then
  icacls "$(cygpath -w "$keydir/key")" /inheritance:r /grant:r "$(whoami):F" >/dev/null 2>&1 || true
fi

remote() {
  ssh -i "$keydir/key" -p "${BULLSEYE_LAN_PORT:-22}" -o IdentitiesOnly=yes -o BatchMode=yes \
    -o ConnectTimeout=10 -o StrictHostKeyChecking=accept-new -o LogLevel=ERROR "$target" "$@"
}

# The compose command on the machine, run from the box's directory.
compose="$docker_cmd compose --env-file .env -f src/deploy/docker-compose.yml -f src/deploy/docker-compose.lan.yml"

update() {
  local ref="${1:-HEAD}" sha
  sha="$(git -C "$root" rev-parse --verify "$ref^{commit}")" || fail "no commit $ref"
  if [[ "$ref" == "HEAD" ]] && [[ -n "$(git -C "$root" status --porcelain --untracked-files=no)" ]]; then
    echo "lan: note: uncommitted changes are not copied; only commit ${sha:0:7} is"
  fi

  # A clean copy of the commit, kept under .superpowers (git-ignored, outside %TEMP%) and removed on exit, with the detector
  # model files its models.json names (they are not in git, D25). They are fetched before anything on the machine changes,
  # and kept between updates in lan-models beside it, so that only a new or changed file is downloaded.
  lan_src="$root/.superpowers/ci/lan-src"
  local src="$lan_src" models="$root/.superpowers/ci/lan-models" file
  rm -rf "$src"; mkdir -p "$src/models" "$models"
  git -C "$root" archive --format=tar "$sha" | tar -x -C "$src"
  while read -r _ file _; do
    if [[ -f "$models/$file" ]]; then cp "$models/$file" "$src/models/"
    elif [[ -f "$root/models/$file" ]]; then cp "$root/models/$file" "$src/models/"; fi
  done < <(bash "$src/deploy/fetch-models.sh" --default "$src/src/Bullseye.Ai.Inference/models.json")
  bash "$src/deploy/fetch-models.sh"
  cp "$src/models/"* "$models/"

  echo "lan: copying ${sha:0:7} to the machine"
  # Built there, the copy takes the models along; built here, the machine needs only the compose files.
  local copy=(git -C "$root" archive --format=tar "$sha")
  [[ "${BULLSEYE_LAN_BUILD:-local}" == "remote" ]] && copy=(tar -c -C "$src" .)
  "${copy[@]}" | remote "set -e
    mkdir -p '$dir'; cd '$dir'
    rm -rf src.new; mkdir src.new
    tar -x -C src.new
    rm -rf src; mv src.new src
    echo '$sha' > src/COMMIT"

  local up="up --build"
  if [[ "${BULLSEYE_LAN_BUILD:-local}" != "remote" ]]; then
    echo "lan: building ${sha:0:7} here"
    docker build --tag bullseye:lan --label "bullseye.commit=$sha" --build-arg "BULLSEYE_COMMIT=$sha" "$src"
    echo "lan: sending the image to the machine"
    docker save bullseye:lan | gzip -1 | remote "gunzip | $docker_cmd load"
    # The build this one replaced is now untagged here; only images labelled as ours are removed, never a prune.
    docker images -q -f dangling=true -f label=bullseye.commit | xargs -r docker image rm >/dev/null 2>&1 || true
    up="up --no-build --pull never"
  fi

  echo "lan: starting it there"
  remote "bash -s" <<EOF
set -euo pipefail
cd '$dir'
command -v docker >/dev/null || { echo "Docker is not installed on the machine" >&2; exit 1; }
if [[ ! -f .env ]]; then
  sed -e "s|^TZ=UTC|TZ=\$(cat /etc/timezone 2>/dev/null || echo UTC)|" \
      -e "s|^# BULLSEYE_CERT_ADDRESSES=.*|BULLSEYE_CERT_ADDRESSES=$host|" \
      src/deploy/.env.example > .env
  chmod 600 .env
  echo "made .env (edit it on the machine for other settings)"
fi
$compose $up --detach --remove-orphans --wait --wait-timeout 180
# Each update leaves the image it replaced untagged, ~0.3 GB on the recordings disk (247 of them,
# 68 GB). Once the new one is healthy, remove only untagged images labelled as ours; never a prune.
$docker_cmd images -q -f dangling=true -f label=bullseye.commit | xargs -r $docker_cmd image rm >/dev/null 2>&1 || true
EOF
  echo "lan: running ${sha:0:7}; open https://<the machine>:8443"
}

case "${1:-update}" in
  update) shift || true; update "${1:-HEAD}" ;;
  logs) remote "cd '$dir' && $compose logs --no-color --tail '${2:-200}' bullseye" ;;
  status) remote "cd '$dir' && $compose ps && echo \"commit: \$(cat src/COMMIT 2>/dev/null || echo none)\"" ;;
  down) remote "cd '$dir' && $compose down" ;;
  info) remote "uname -srm; (systemd-detect-virt 2>/dev/null || echo virt: unknown); id -nG; $docker_cmd version --format 'client {{.Client.Version}} server {{.Server.Version}}'; $docker_cmd info --format 'driver={{.Driver}} security={{.SecurityOptions}} root={{.DockerRootDir}}' 2>&1; $docker_cmd buildx version 2>&1; command -v snap >/dev/null && snap list docker 2>/dev/null; ls -ld /var/lib/docker/tmp 2>&1" ;;
  *) fail "unknown command $1 (update, logs, status, down, info)" ;;
esac
