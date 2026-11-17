#!/usr/bin/env bash
# Builds Bullseye from this checkout and runs it on a machine on the LAN, over SSH. That machine needs
# Docker with the compose plugin, tar, gzip and bash; nothing else. This machine needs Docker to build.
#
#   bash deploy/lan.sh [update [REF]]   build REF (default HEAD, committed code only) here, send the image
#                                       and the compose files over, and (re)start the box there;
#                                       recordings, data and .env are kept. Nothing on the machine changes
#                                       until the new image is built and loaded there. Ends by checking that
#                                       the box runs and turns healthy (the image's healthcheck); fails if not
#   bash deploy/lan.sh start            start the box that is there (no build, no pull), then the same check:
#                                       the recovery when an update left it stopped or only created
#   bash deploy/lan.sh logs [N]         the last N lines of the box's log (default 200)
#   bash deploy/lan.sh status           the container, also when stopped or only created, and the commit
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
#   BULLSEYE_LAN_WAIT   how long update and start wait for the box to turn healthy, in seconds (240)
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

# The last step of update and start: the box's container exists, runs, and turns healthy (the image's healthcheck) within
# BULLSEYE_LAN_WAIT seconds. Created, exited or gone fails at once, since nothing would start it. On failure it prints the
# state and the command that starts the box, and exits non-zero (incident 2026-11-16: an update left the container only
# created, and nothing said so for 11 hours).
check_running() {
  local state rc=0
  state="$( { printf 'dir=%q wait=%q docker_cmd=%q compose=%q\n' "$dir" "${BULLSEYE_LAN_WAIT:-240}" "$docker_cmd" "$compose"
    cat <<'EOF'
cd "$dir" 2>/dev/null || { echo "no box on the machine"; exit 1; }
id="$($compose ps -a -q bullseye 2>/dev/null | head -n 1)"
[ -n "$id" ] || { echo "no container"; exit 1; }
deadline=$((SECONDS + wait))
while :; do
  s="$($docker_cmd inspect -f '{{.State.Status}} {{if .State.Health}}{{.State.Health.Status}}{{else}}none{{end}}' "$id" 2>/dev/null)" || s="gone"
  case "$s" in
    "running healthy" | "running none") echo "$s"; exit 0 ;;
    running* | restarting*) ;;
    *) echo "$s"; exit 1 ;;
  esac
  [ "$SECONDS" -lt "$deadline" ] || { echo "$s"; exit 2; }
  sleep 3
done
EOF
  } | remote "bash -s")" || rc=$?
  state="${state##*$'\n'}"; state="${state% none}"; state="${state// /, }"
  [[ -n "$state" ]] || state="unknown, the machine did not answer"
  case "$rc" in
    0) echo "lan: the box is running ($state)" ;;
    2) echo "lan: the box is NOT healthy after ${BULLSEYE_LAN_WAIT:-240}s (state: $state); its log: bash deploy/lan.sh logs" >&2; exit 1 ;;
    *) echo "lan: the box is NOT running (state: $state); start it with: bash deploy/lan.sh start" >&2; exit 1 ;;
  esac
}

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

  # Nothing on the machine changes until the new image is there: built here, it is built, the compose files go to src.new
  # and the image is loaded; built there, the copy goes to src.new and is built from there. A failure up to this point leaves
  # the running box, the src its compose files are in, and its image as they were.
  local mode="${BULLSEYE_LAN_BUILD:-local}"
  if [[ "$mode" != "remote" ]]; then
    echo "lan: building ${sha:0:7} here"
    docker build --tag bullseye:lan --label "bullseye.commit=$sha" --build-arg "BULLSEYE_COMMIT=$sha" "$src" \
      || fail "the build failed; nothing on the machine was changed"
  fi

  echo "lan: copying ${sha:0:7} to the machine"
  # Built there, the copy takes the models along; built here, the machine needs only the compose files.
  local copy=(git -C "$root" archive --format=tar "$sha")
  [[ "$mode" == "remote" ]] && copy=(tar -c -C "$src" .)
  "${copy[@]}" | remote "set -e
    mkdir -p '$dir'; cd '$dir'
    rm -rf src.new; mkdir src.new
    tar -x -C src.new
    echo '$sha' > src.new/COMMIT" \
    || fail "copying to the machine failed; the box was not touched"

  if [[ "$mode" != "remote" ]]; then
    echo "lan: sending the image to the machine"
    docker save bullseye:lan | gzip -1 | remote "gunzip | $docker_cmd load" \
      || fail "sending or loading the image failed; the box was not touched"
    # The build this one replaced is now untagged here; only images labelled as ours are removed, never a prune.
    docker images -q -f dangling=true -f label=bullseye.commit | xargs -r docker image rm >/dev/null 2>&1 || true
  else
    echo "lan: building ${sha:0:7} there"
    remote "cd '$dir' && $docker_cmd compose -f src.new/deploy/docker-compose.yml -f src.new/deploy/docker-compose.lan.yml build" \
      || fail "the build on the machine failed; the box was not touched"
  fi

  echo "lan: starting it there"
  local started=1
  remote "bash -s" <<EOF || started=0
set -euo pipefail
cd '$dir'
command -v docker >/dev/null || { echo "Docker is not installed on the machine" >&2; exit 1; }
# Only now, with the new image there, does the copy replace the src that the running box's compose files are in.
rm -rf src.old
if [[ -d src ]]; then mv src src.old; fi
mv src.new src
rm -rf src.old
if [[ ! -f .env ]]; then
  sed -e "s|^TZ=UTC|TZ=\$(cat /etc/timezone 2>/dev/null || echo UTC)|" \
      -e "s|^# BULLSEYE_CERT_ADDRESSES=.*|BULLSEYE_CERT_ADDRESSES=$host|" \
      src/deploy/.env.example > .env
  chmod 600 .env
  echo "made .env (edit it on the machine for other settings)"
fi
$compose up --no-build --pull never --detach --remove-orphans --wait --wait-timeout 180
# Each update leaves the image it replaced untagged, ~0.3 GB on the recordings disk (247 of them,
# 68 GB). Once the new one is healthy, remove only untagged images labelled as ours; never a prune.
$docker_cmd images -q -f dangling=true -f label=bullseye.commit | xargs -r $docker_cmd image rm >/dev/null 2>&1 || true
EOF
  [[ "$started" == 1 ]] || echo "lan: the start step failed; checking the box" >&2
  check_running
  [[ "$started" == 1 ]] || fail "the start step failed, though the box is running; see: bash deploy/lan.sh status"
  echo "lan: running ${sha:0:7}; open https://<the machine>:8443"
}

start() {
  echo "lan: starting the box there"
  remote "cd '$dir' && $compose up --detach --no-build --pull never" || echo "lan: the start step failed; checking the box" >&2
  check_running
}

case "${1:-update}" in
  update) shift || true; update "${1:-HEAD}" ;;
  start) start ;;
  logs) remote "cd '$dir' && $compose logs --no-color --tail '${2:-200}' bullseye" ;;
  status) remote "cd '$dir' && $compose ps -a && echo \"commit: \$(cat src/COMMIT 2>/dev/null || echo none)\"" ;;
  down) remote "cd '$dir' && $compose down" ;;
  info) remote "uname -srm; (systemd-detect-virt 2>/dev/null || echo virt: unknown); id -nG; $docker_cmd version --format 'client {{.Client.Version}} server {{.Server.Version}}'; $docker_cmd info --format 'driver={{.Driver}} security={{.SecurityOptions}} root={{.DockerRootDir}}' 2>&1; $docker_cmd buildx version 2>&1; command -v snap >/dev/null && snap list docker 2>/dev/null; ls -ld /var/lib/docker/tmp 2>&1" ;;
  *) fail "unknown command $1 (update, start, logs, status, down, info)" ;;
esac
