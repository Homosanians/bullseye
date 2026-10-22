#!/usr/bin/env bash
# Builds and runs Bullseye from this checkout on a machine on the LAN, over SSH. That machine needs
# Docker with the compose plugin, tar and bash; nothing else.
#
#   bash deploy/lan.sh [update [REF]]   copy REF (default HEAD, committed code only), build it there and
#                                       (re)start the box; recordings, data and .env are kept
#   bash deploy/lan.sh logs [N]         the last N lines of the box's log (default 200)
#   bash deploy/lan.sh status           the container and the commit that runs
#   bash deploy/lan.sh down             stop the box (its data and recordings stay)
#
# Where it connects, read from git-ignored files next to this script and never printed:
#   deploy/machine.secret   the machine, as host or user@host
#   deploy/key.secret       the SSH private key
# Settings from the environment:
#   BULLSEYE_LAN_USER   the user when machine.secret has none
#   BULLSEYE_LAN_PORT   the SSH port (22)
#   BULLSEYE_LAN_DIR    the directory on the machine (bullseye-lan, under the user's home)
#   BULLSEYE_LAN_SUDO=1 run docker through sudo (when the user is not in the docker group)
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
trap 'rm -rf "$keydir"' EXIT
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

  echo "lan: copying ${sha:0:7} to the machine"
  git -C "$root" archive --format=tar "$sha" | remote "set -e
    mkdir -p '$dir'; cd '$dir'
    rm -rf src.new; mkdir src.new
    tar -x -C src.new
    rm -rf src; mv src.new src
    echo '$sha' > src/COMMIT"

  echo "lan: building and starting it there (the first build takes several minutes)"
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
$compose up --build --detach --remove-orphans --wait --wait-timeout 180
EOF
  echo "lan: running ${sha:0:7}; open https://<the machine>:8443"
}

case "${1:-update}" in
  update) shift || true; update "${1:-HEAD}" ;;
  logs) remote "cd '$dir' && $compose logs --no-color --tail '${2:-200}' bullseye" ;;
  status) remote "cd '$dir' && $compose ps && echo \"commit: \$(cat src/COMMIT 2>/dev/null || echo none)\"" ;;
  down) remote "cd '$dir' && $compose down" ;;
  *) fail "unknown command $1 (update, logs, status, down)" ;;
esac
