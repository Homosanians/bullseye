#!/usr/bin/env bash
# Builds a commit of Bullseye (origin/main by default) and runs it on a machine on the LAN, over SSH. That machine needs
# Docker with the compose plugin, tar, gzip, bash, setsid and flock (util-linux); nothing else. This machine needs Docker
# to build. One update or start runs on the machine at a time: another fails at once, before it changes anything.
#
#   bash deploy/lan.sh [update [REF]]   build REF (committed code only) here, send the image and the compose
#                                       files over, and (re)start the box there. REF defaults to origin/main,
#                                       fetched first, so what runs is what was merged, not this checkout;
#                                       give HEAD (or a branch or commit) to deploy something else;
#                                       recordings, data and .env are kept. Nothing on the machine changes
#                                       until the new image is built and loaded there. Ends by checking that
#                                       the box runs and turns healthy (the image's healthcheck); if not, the
#                                       earlier compose files are put back, the update fails, and it prints
#                                       the command that rolls back to the earlier commit
#   bash deploy/lan.sh start            start the box that is there (no build, no pull), then the same check:
#                                       the recovery when an update left it stopped or only created. Compose
#                                       starts the existing container when it matches; it recreates it when
#                                       the bullseye:lan image, the compose files or .env changed since the
#                                       container was made (after a failed update, typically the new image)
#   bash deploy/lan.sh logs [N]         the last N lines of the box's log (default 200)
#   bash deploy/lan.sh status           the container, also when stopped or only created, the commit, and the version
#                                       of its image (its label, 0.0.0-lan, and src/COMMIT; nothing is run in it)
#   bash deploy/lan.sh down             stop the box (its data and recordings stay)
#   bash deploy/lan.sh info             the machine's Docker set-up, for diagnosing a failed build
#
# Where it connects, read from git-ignored files next to this script and never printed:
#   deploy/machine.secret   the machine, as host or user@host
#   deploy/key.secret       the SSH private key
# Errors from the machine pass through a filter that replaces its name, the user and /home/<user> first.
# Settings from the environment:
#   BULLSEYE_LAN_USER   the user when machine.secret has none
#   BULLSEYE_LAN_PORT   the SSH port (22)
#   BULLSEYE_LAN_DIR    the directory on the machine (bullseye-lan, under the user's home)
#   BULLSEYE_LAN_SUDO=1 run docker through sudo (when the user is not in the docker group)
#   BULLSEYE_LAN_WAIT   seconds that update and start wait for the box to turn healthy: 300 to 1800 (300). Both
#                       compose's --wait-timeout and the check after it use it
#   BULLSEYE_LAN_BUILD=remote  build on the machine instead. That fails inside an unprivileged
#                              Proxmox LXC, where BuildKit cannot mount its snapshots, hence the default
#
# On the first update, the machine's .env is made from .env.example with the machine's address for the
# box's certificate, BULLSEYE_VERSION=0.0.0-lan and no admin password: the first person to open https://<machine>:8443 makes
# the admin account. Edit that .env on the machine for anything else; updates never overwrite it. Every compose call here
# gives compose BULLSEYE_VERSION=0.0.0-lan through .lan-version.env in the box's directory, after .env, so an older .env
# without it works as before. Compose run by hand on the machine, from the box's directory, needs it too:
#   BULLSEYE_VERSION=0.0.0-lan docker compose --env-file .env -f src/deploy/docker-compose.yml -f src/deploy/docker-compose.lan.yml ps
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
lan_user="${target%%@*}"
dir="${BULLSEYE_LAN_DIR:-bullseye-lan}"
docker_cmd="docker"
[[ "${BULLSEYE_LAN_SUDO:-}" == "1" ]] && docker_cmd="sudo docker"

# One wait, checked here so that nothing in it reaches a shell on the machine: digits only, 300 to 1800 seconds.
wait_s="${BULLSEYE_LAN_WAIT:-300}"
[[ "$wait_s" =~ ^[0-9]+$ ]] || fail "BULLSEYE_LAN_WAIT must be a number of seconds"
wait_s=$((10#$wait_s))
(( wait_s >= 300 )) || wait_s=300
(( wait_s <= 1800 )) || wait_s=1800

# The filter for what the machine writes to standard error: its name, the user and /home/<user> become placeholders.
re_escape() { printf '%s' "$1" | sed 's/[][\.*^$/#]/\\&/g'; }
scrub_host="$(re_escape "$host")"
scrub_user="$(re_escape "$lan_user")"
scrub() { sed -e "s#/home/$scrub_user#/home/<user>#g" -e "s#$scrub_host#<the machine>#g" -e "s#\\b$scrub_user\\b#<user>#g"; }

# OpenSSH refuses a private key that others may read. Use a private copy, removed on exit.
keydir="$(mktemp -d)"
lan_src=""  # an update's clean copy of the commit, removed on exit too, even after a failure
trap 'rm -rf "$keydir"; [[ -z "$lan_src" ]] || rm -rf "$lan_src"' EXIT
tr -d '\r' < "$here/key.secret" > "$keydir/key"
chmod 600 "$keydir/key"
if command -v icacls >/dev/null 2>&1; then
  icacls "$(cygpath -w "$keydir/key")" /inheritance:r /grant:r "$(whoami):F" >/dev/null 2>&1 || true
fi

# A command on the machine. Its standard output passes as it is; its standard error (ssh's and the command's) is scrubbed.
remote() {
  local rc=0
  { ssh -i "$keydir/key" -p "${BULLSEYE_LAN_PORT:-22}" -o IdentitiesOnly=yes -o BatchMode=yes \
      -o ConnectTimeout=10 -o StrictHostKeyChecking=accept-new -o LogLevel=ERROR "$target" "$@" 2>&1 1>&3 3>&- \
      | scrub >&2 || rc=${PIPESTATUS[0]}; } 3>&1
  return "$rc"
}

# The version a LAN build reports (ProductVersion): not a release, so a SemVer prerelease of 0.0.0; the commit ends it.
lan_version="0.0.0-lan"
# Compose on the machine is given that version as BULLSEYE_VERSION: the base compose file's image line needs one, and Compose
# reads it before the LAN file replaces the image. It comes from an env file of its own in the box's directory, written before
# each compose call and given after .env, so it wins over a version there while every other value of .env stays; docker
# reads it itself, so through sudo the command is still plain docker. The machine's .env is left as it is.
version_env=".lan-version.env"
# Written to a name of its own and moved into place, so a reader (status runs without the lock) never sees it half-written.
write_version="printf 'BULLSEYE_VERSION=%s\\n' '$lan_version' >$version_env.\$\$ && mv -f $version_env.\$\$ $version_env"
# The compose command on the machine, run from the box's directory after $write_version.
compose="$docker_cmd compose --env-file .env --env-file $version_env -f src/deploy/docker-compose.yml -f src/deploy/docker-compose.lan.yml"

# One update or start at a time on the machine: a flock (util-linux) on .lan.lock in the box's directory, on fd 9. Every step
# that changes the box takes it, and fails at once when it is taken (exit 75). The detached compose up inherits the fd, so the
# lock lives as long as compose does, also when this side was interrupted while polling. Restoring and cleaning up wait for it
# briefly, since the detached up may still be exiting.
lock_now="exec 9>>.lan.lock && flock -n -E 75 9"
lock_wait="exec 9>>.lan.lock && flock -w 30 -E 75 9"
# remote_failed <exit code> <message>: fails with the message, or with the lock's when the code is 75.
remote_failed() {
  [[ "$1" == 75 ]] && fail "an update is already running on the box; nothing was changed"
  fail "$2"
}

# The command, run in the box's directory with the lock on fd 9, that starts compose up detached on the machine (setsid nohup) so
# that a dropped SSH connection cannot stop it half-way (incident 2026-11-16: the container was recreated and never started).
# Its output goes to up.log and its exit code to up.rc. $1: more arguments for up.
launch_up() {
  printf '%s' "$write_version && rm -f up.rc && (setsid nohup bash -c '$compose up --no-build --pull never --detach $1 --wait --wait-timeout $wait_s; echo \$? > up.rc' > up.log 2>&1 < /dev/null &)"
}

# Polls for up.rc, riding out failed polls; returns zero when compose up exited zero.
poll_up() {
  local rc="" i=0 n=$(( (wait_s + 60) / 5 ))
  while (( i < n )); do
    rc="$(remote "cat '$dir/up.rc' 2>/dev/null || true" 2>/dev/null)" || rc=""
    [[ -z "$rc" ]] || break
    sleep 5
    i=$((i + 1))
  done
  [[ "$rc" == 0 ]] && return 0
  echo "lan: compose up ${rc:+exited $rc}${rc:-did not finish}; the end of its output:" >&2
  remote "tail -n 20 '$dir/up.log' 2>/dev/null || true" 2>/dev/null | scrub >&2 || true
  return 1
}

# The last step of update and start: the box's container exists, runs, and turns healthy (the image's healthcheck) within
# the wait. Created, exited or gone fails at once, since nothing would start it; unhealthy fails once the healthcheck's start
# period and one interval have passed. On failure it prints the state and the command that starts the box, and returns
# non-zero (incident 2026-11-16: an update left the container only created, and nothing said so for 11 hours).
check_running() {
  local state rc=0
  state="$( { printf 'dir=%q wait=%q docker_cmd=%q compose=%q write_version=%q\n' "$dir" "$wait_s" "$docker_cmd" "$compose" "$write_version"
    cat <<'EOF'
cd "$dir" 2>/dev/null || { echo "no box on the machine"; exit 1; }
eval "$write_version"
id="$($compose ps -a -q bullseye 2>/dev/null | head -n 1)"
[ -n "$id" ] || { echo "no container"; exit 1; }
# The healthcheck's start period plus one interval, in seconds (160 for the image's 40 s and 120 s when it cannot be read).
set -- $($docker_cmd inspect -f '{{with .Config.Healthcheck}}{{json .StartPeriod}} {{json .Interval}}{{end}}' "$id" 2>/dev/null || true)
case "${1:-x}${2:-x}" in
  *[!0-9]*) grace=160 ;;
  *) grace=$(( ($1 + $2) / 1000000000 )) ;;
esac
elapsed=0
while :; do
  s="$($docker_cmd inspect -f '{{.State.Status}} {{if .State.Health}}{{.State.Health.Status}}{{else}}none{{end}}' "$id" 2>/dev/null)" || s="gone"
  case "$s" in
    "running healthy" | "running none") echo "$s"; exit 0 ;;
    "running unhealthy") [ "$elapsed" -lt "$grace" ] || { echo "$s"; exit 2; } ;;
    running* | restarting*) ;;
    *) echo "$s"; exit 1 ;;
  esac
  [ "$elapsed" -lt "$wait" ] || { echo "$s"; exit 2; }
  sleep 3
  elapsed=$((elapsed + 3))
done
EOF
  } | remote "bash -s")" || rc=$?
  state="${state##*$'\n'}"; state="${state% none}"; state="${state// /, }"
  [[ -n "$state" ]] || state="unknown, the machine did not answer"
  case "$rc" in
    0) echo "lan: the box is running ($state)"; return 0 ;;
    2) echo "lan: the box is NOT healthy (state: $state); its log: bash deploy/lan.sh logs" >&2 ;;
    *) echo "lan: the box is NOT running (state: $state); start it with: bash deploy/lan.sh start" >&2 ;;
  esac
  return 1
}

# Compose on the machine takes two env files (.env, then the version file) from 2.17 on. Checked first, before anything is
# built, copied or changed, so an older Compose fails the update with the box as it was.
check_compose_version() {
  local v major minor
  v="$(remote "$docker_cmd compose version --short" 2>/dev/null)" || fail "could not read the Compose version on the machine; nothing was changed"
  v="${v#v}"; major="${v%%.*}"; minor="${v#*.}"; minor="${minor%%.*}"
  [[ "$major" =~ ^[0-9]+$ && "$minor" =~ ^[0-9]+$ ]] || fail "the machine's Compose version '$v' is not one this script reads; nothing was changed"
  (( major > 2 || (major == 2 && minor >= 17) )) \
    || fail "the machine has Compose $v; this script needs Compose 2.17 or newer (two --env-file options). Nothing was changed"
}

update() {
  local ref="${1:-origin/main}" sha
  # A remote-tracking ref is only as new as the last fetch: fetch its branch first, so the default deploys what is merged now. The
  # branch is the ref up to a revision suffix (origin/main~1 fetches main); the ref itself is resolved after.
  if [[ "$ref" == origin/* ]]; then
    local branch="${ref#origin/}"
    branch="${branch%%[~^@:]*}"
    [[ -n "$branch" ]] || fail "no branch in $ref"
    git -C "$root" fetch --quiet origin "$branch" || fail "could not fetch $branch from origin; nothing was changed"
  fi
  sha="$(git -C "$root" rev-parse --verify "$ref^{commit}")" || fail "no commit $ref"
  if [[ "$ref" == "HEAD" ]] && [[ -n "$(git -C "$root" status --porcelain --untracked-files=no)" ]]; then
    echo "lan: note: uncommitted changes are not copied; only commit ${sha:0:7} is"
  fi
  check_compose_version

  # A clean copy of the commit, kept under .superpowers (git-ignored, outside %TEMP%) and removed on exit, with the detector
  # model files its models.json names (they are not in git). They are fetched before anything on the machine changes,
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
    docker build --tag bullseye:lan --label "bullseye.commit=$sha" --build-arg "BULLSEYE_VERSION=$lan_version" --build-arg "BULLSEYE_COMMIT=$sha" "$src" \
      || fail "the build failed; nothing on the machine was changed"
  fi

  echo "lan: copying ${sha:0:7} to the machine"
  # Built there, the copy takes the models along; built here, the machine needs only the compose files.
  local copy=(git -C "$root" archive --format=tar "$sha")
  [[ "$mode" == "remote" ]] && copy=(tar -c -C "$src" .)
  "${copy[@]}" | remote "set -e
    mkdir -p '$dir'; cd '$dir'
    $lock_now
    rm -rf src.new; mkdir src.new
    tar -x -C src.new
    echo '$sha' > src.new/COMMIT" \
    || remote_failed $? "copying to the machine failed; the box was not touched"

  if [[ "$mode" != "remote" ]]; then
    echo "lan: sending the image to the machine"
    docker save bullseye:lan | gzip -1 | remote "cd '$dir' && $lock_now && gunzip | $docker_cmd load" \
      || remote_failed $? "sending or loading the image failed; the box was not touched"
    # The build this one replaced is now untagged here; only images labelled as ours are removed, never a prune.
    docker images -q -f dangling=true -f label=bullseye.commit | xargs -r docker image rm >/dev/null 2>&1 || true
  else
    echo "lan: building ${sha:0:7} there"
    remote "cd '$dir' && $lock_now && $write_version && $docker_cmd compose --env-file $version_env -f src.new/deploy/docker-compose.yml -f src.new/deploy/docker-compose.lan.yml build --build-arg BULLSEYE_VERSION=$lan_version --build-arg BULLSEYE_COMMIT=$sha" \
      || remote_failed $? "the build on the machine failed; the box was not touched"
  fi

  # The commit that runs now, for the rollback command.
  local before
  before="$(remote "cat '$dir/src/COMMIT' 2>/dev/null || true")" || before=""
  [[ "$before" =~ ^[0-9a-f]{40}$ ]] || before=""

  echo "lan: starting it there"
  # The copy replaces the src that the running box's compose files are in only now, with the new image there. The earlier
  # one stays as src.prev until the box is healthy. When the second move fails, src is put back. Under the lock, which the
  # detached compose up then holds until it ends.
  remote "bash -s" <<EOF || remote_failed $? "putting the new compose files in place failed; the box was not touched"
set -euo pipefail
cd '$dir'
command -v docker >/dev/null || { echo "Docker is not installed on the machine" >&2; exit 1; }
$lock_now
rm -rf src.prev
if [[ -d src ]]; then mv src src.prev; fi
if ! mv src.new src; then
  if [[ -d src.prev ]]; then mv src.prev src; fi
  exit 1
fi
if [[ ! -f .env ]]; then
  sed -e "s|^TZ=UTC|TZ=\$(cat /etc/timezone 2>/dev/null || echo UTC)|" \
      -e "s|^# BULLSEYE_CERT_ADDRESSES=.*|BULLSEYE_CERT_ADDRESSES=$host|" \
      -e "s|^BULLSEYE_VERSION=.*|BULLSEYE_VERSION=$lan_version|" \
      src/deploy/.env.example > .env
  chmod 600 .env
  echo "made .env (edit it on the machine for other settings)"
fi
$(launch_up --remove-orphans)
EOF

  local started=1
  poll_up || { started=0; echo "lan: the start step failed; checking the box" >&2; }
  # Restoring and cleaning up act only while src is still this update's: another update may have followed.
  local ours="$lock_wait && [ \"\$(cat src/COMMIT 2>/dev/null)\" = '$sha' ]"
  if ! check_running; then
    remote "cd '$dir' && $ours && [ -d src.prev ] && rm -rf src.failed && mv src src.failed && mv src.prev src" \
      && echo "lan: the earlier compose files are back in place" >&2
    if [[ -n "$before" ]]; then echo "lan: rollback: bash deploy/lan.sh update $before" >&2
    else echo "lan: no earlier commit is known to roll back to" >&2; fi
    exit 1
  fi
  [[ "$started" == 1 ]] || fail "the start step failed, though the box is running; see: bash deploy/lan.sh status"
  # Each update leaves the image it replaced untagged, ~0.3 GB on the recordings disk (one server had
  # 247 of them, 68 GB). Once the new one is healthy, remove only untagged images labelled as ours, never a prune, and the earlier src.
  remote "cd '$dir' && $ours && rm -rf src.prev src.failed && $docker_cmd images -q -f dangling=true -f label=bullseye.commit | xargs -r $docker_cmd image rm >/dev/null 2>&1 || true" || true
  echo "lan: running ${sha:0:7}; open https://<the machine>:8443"
}

start() {
  echo "lan: starting the box there"
  local rc=0
  remote "cd '$dir' && $lock_now && $(launch_up '')" || rc=$?
  [[ "$rc" != 75 ]] || remote_failed 75 ""
  { [[ "$rc" == 0 ]] && poll_up; } || echo "lan: the start step failed; checking the box" >&2
  check_running || exit 1
}

case "${1:-update}" in
  update) shift || true; update "${1:-origin/main}" ;;
  start) start ;;
  logs) remote "cd '$dir' && $write_version && $compose logs --no-color --tail '${2:-200}' bullseye" ;;
  # The version is the container's image label (the Dockerfile's BULLSEYE_VERSION) with the commit in src/COMMIT. Nothing is
  # run in the container: an image older than --version would start a second control plane there, fighting for the database
  # and the ports. An image built before the label says so.
  status) remote "cd '$dir' && $write_version && $compose ps -a && echo \"commit: \$(cat src/COMMIT 2>/dev/null || echo none)\" \
    && id=\"\$($compose ps -a -q bullseye 2>/dev/null | head -n 1)\" \
    && if [ -z \"\$id\" ]; then echo 'version: none (no container)'; \
       else v=\"\$($docker_cmd inspect --format '{{index .Config.Labels \"org.opencontainers.image.version\"}}' \"\$id\" 2>/dev/null)\"; \
         if [ -z \"\$v\" ]; then echo 'version: older build (no version label)'; \
         else echo \"version: \$v+\$(cat src/COMMIT 2>/dev/null || echo unknown)\"; fi; fi" ;;
  down) remote "cd '$dir' && $write_version && $compose down" ;;
  info) remote "uname -srm; (systemd-detect-virt 2>/dev/null || echo virt: unknown); id -nG; $docker_cmd version --format 'client {{.Client.Version}} server {{.Server.Version}}'; $docker_cmd info --format 'driver={{.Driver}} security={{.SecurityOptions}} root={{.DockerRootDir}}' 2>&1; printf 'compose '; $docker_cmd compose version --short 2>&1; $docker_cmd buildx version 2>&1; command -v snap >/dev/null && snap list docker 2>/dev/null; ls -ld /var/lib/docker/tmp 2>&1" ;;
  *) fail "unknown command $1 (update, start, logs, status, down, info)" ;;
esac
