#!/usr/bin/env bash
# Tests of deploy/lan.sh that need no machine and no Docker: ssh, docker, setsid, mv and sleep are stubs on the PATH. ssh runs
# the remote command here, in a fake home; docker logs what it is asked and answers from files (the container's state after
# `up`). lan.sh runs from a throwaway git repository with a stub fetch-models.sh, so an update builds nothing and downloads
# nothing. They cover the check after an update or a start (a container left created fails with the start hint; healthy passes;
# unhealthy fails after the start period), the earlier src kept until healthy and put back with the rollback command, a failed
# build, load or move leaving the running box's src, compose up detached and riding out dropped polls, the wait's validation and
# bounds, status listing stopped containers, and that nothing printed names the machine or its user, even when ssh does.
# Run: bash deploy/lan.test.sh
set -uo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
repo="$(cd "$here/.." && pwd)"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
failed=0
pass() { echo "PASS $1"; }
fail() { echo "FAIL $1: $2"; failed=1; }
status_before="$(git -C "$repo" status --porcelain 2>/dev/null || true)"
real_mv="$(command -v mv)"
real_sleep="$(command -v sleep)"

mkdir -p "$work/bin"
# ssh: skips its options, logs the call, and runs the rest as one command line in the fake home, with standard input passed on.
# $STUB/ssh_noise: first writes the machine, the user and their home to standard error, as ssh's warnings do. $STUB/drops holds
# a count: that many polls for up.rc fail as a dropped connection does.
cat >"$work/bin/ssh" <<'EOF'
#!/usr/bin/env bash
while [ $# -gt 0 ]; do
  case "$1" in
    -i | -p | -o) shift 2 ;;
    *) shift; break ;;
  esac
done
echo "ssh" >>"$STUB/ssh.log"
printf '%s\n' "$*" >>"$STUB/ssh_commands"
[ -f "$STUB/ssh_noise" ] && echo "Warning: added 'secretbox.example' for tester; cd /home/tester/bullseye-lan failed" >&2
case "$*" in
  "cat "*up.rc*)
    if [ -f "$STUB/drops" ] && [ "$(cat "$STUB/drops")" -gt 0 ]; then
      echo $(( $(cat "$STUB/drops") - 1 )) >"$STUB/drops"
      echo "Connection to secretbox.example closed by remote host." >&2
      exit 255
    fi ;;
esac
cd "$STUB/home" && exec bash -c "$*"
EOF
# docker: logs each call to $STUB/log. build fails when $STUB/build_fails exists, load when $STUB/load_fails does. compose up
# writes the container's state ($STUB/up_leaves, default "running healthy") to $STUB/states and fails when $STUB/up_fails
# exists. inspect answers the first line of $STUB/states and drops it while more than one is left; asked for the healthcheck,
# it answers the image's: a start period of 40 s and an interval of 120 s.
cat >"$work/bin/docker" <<'EOF'
#!/usr/bin/env bash
case "$1" in
  build) echo "build $*" >>"$STUB/log"; [ ! -f "$STUB/build_fails" ] ;;
  save) echo "image bytes" ;;
  load) cat >/dev/null; echo "load" >>"$STUB/log"; [ ! -f "$STUB/load_fails" ] ;;
  images | image) exit 0 ;;
  inspect)
    case "$*" in *Healthcheck*) echo "40000000000 120000000000"; exit 0 ;; esac
    # The image's version label, as the container carries it: $STUB/label, empty for an image built before the label.
    case "$*" in *image.version*) echo "label" >>"$STUB/log"; cat "$STUB/label" 2>/dev/null || echo; exit 0 ;; esac
    echo "inspect" >>"$STUB/log"
    [ -f "$STUB/states" ] || exit 1
    head -n 1 "$STUB/states"
    if [ "$(wc -l <"$STUB/states")" -gt 1 ]; then tail -n +2 "$STUB/states" >"$STUB/states.next"; mv "$STUB/states.next" "$STUB/states"; fi ;;
  compose)
    shift
    # compose version --short: $STUB/compose_version, else a current one.
    if [ "${1:-}" = version ]; then echo "compose version" >>"$STUB/log"; cat "$STUB/compose_version" 2>/dev/null || echo 2.29.1; exit 0; fi
    first="${1:-} ${2:-}"
    # The version the base compose file's image line is read with, as Compose finds it: the shell's, else the last env file
    # that sets it (a later --env-file wins over an earlier one); a missing env file fails as Compose does.
    from_files=""
    while [ $# -gt 0 ]; do
      case "$1" in
        --env-file)
          [ -f "$2" ] || { echo "couldn't find env file: $2" >&2; exit 1; }
          v="$(sed -n 's/^BULLSEYE_VERSION=//p' "$2" | tail -n 1)"; [ -z "$v" ] || from_files="$v"
          shift 2 ;;
        -f) shift 2 ;;
        *) break ;;
      esac
    done
    echo "compose $*" >>"$STUB/log"
    # The first option of every call but the build (made before the first .env exists): .env, so its values are read first.
    [ "$1" = build ] || echo "$first" >>"$STUB/first_env"
    # One line a call; a version from the shell is marked, since sudo would drop it.
    if [ -n "${BULLSEYE_VERSION:-}" ]; then echo "shell:$BULLSEYE_VERSION"; else echo "${from_files:-unset}"; fi >>"$STUB/versions"
    case "$1" in
      up)
        # $STUB/other: stands in for a later update that put its own commit in src meanwhile.
        [ ! -f "$STUB/other" ] || bash "$STUB/other"
        if [ -f "$STUB/up_leaves" ]; then cp "$STUB/up_leaves" "$STUB/states"; else echo "running healthy" >"$STUB/states"; fi
        [ ! -f "$STUB/up_fails" ] ;;
      ps)
        if [ "${*#*-q}" != "$*" ]; then [ -f "$STUB/states" ] && echo 0123456789ab; exit 0; fi
        echo "NAME STATUS"; [ -f "$STUB/states" ] && echo "bullseye-lan-bullseye-1 $(head -n 1 "$STUB/states")"; exit 0 ;;
      build) [ ! -f "$STUB/build_fails" ] ;;
      # The control host's --version in a running container; a stopped or created one cannot exec.
      # status must never start a host in the container: an older image has no --version and would start a second control plane.
      exec) echo "compose exec" >>"$STUB/log"; exit 1 ;;
    esac ;;
esac
EOF
# setsid: logs whether it holds the lock's fd 9 (inherited from the step that took the lock), then runs the rest. flock: logs
# its arguments; when $STUB/locked exists the lock is taken, and it exits with the code -E names, as util-linux's does.
# mv: fails moving src.new when $STUB/mv_fails exists. sleep: a short real one.
printf '#!/usr/bin/env bash\nif { : >&9; } 2>/dev/null; then echo "setsid fd9" >>"$STUB/log"; else echo "setsid" >>"$STUB/log"; fi\nexec "$@"\n' >"$work/bin/setsid"
cat >"$work/bin/flock" <<'EOF'
#!/usr/bin/env bash
echo "flock $*" >>"$STUB/log"
code=1
while [ $# -gt 0 ]; do
  case "$1" in
    -E) code="$2"; shift 2 ;;
    -w) shift 2 ;;
    *) shift ;;
  esac
done
[ ! -f "$STUB/locked" ] || exit "$code"
EOF
printf '#!/usr/bin/env bash\nif [ -f "$STUB/mv_fails" ] && [ "$1" = src.new ]; then exit 1; fi\ncase "${*: -1}" in .lan-version.env) echo "mv-version" >>"$STUB/log" ;; esac\nexec "%s" "$@"\n' "$real_mv" >"$work/bin/mv"
printf '#!/usr/bin/env bash\nexec "%s" 0.01\n' "$real_sleep" >"$work/bin/sleep"
# sudo: runs the command with a cleared environment but PATH and STUB, as sudo's env_reset does.
printf '#!/usr/bin/env bash\necho "sudo $*" >>"$STUB/sudo.log"\nexec env -i PATH="$PATH" STUB="$STUB" "$@"\n' >"$work/bin/sudo"
chmod +x "$work/bin/"*
export PATH="$work/bin:$PATH"

# The throwaway repository: lan.sh as it is here, a fetch-models.sh that names one model and writes its file, a models.json and
# an .env.example. The secrets name a machine and a user the output must never show.
src="$work/repo"
mkdir -p "$src/deploy" "$src/src/Bullseye.Ai.Inference"
cp "$here/lan.sh" "$src/deploy/lan.sh"
cat >"$src/deploy/fetch-models.sh" <<'EOF'
#!/usr/bin/env bash
if [ "${1:-}" = --default ]; then echo "default m.onnx 00"; exit 0; fi
mkdir -p "$(cd "$(dirname "$0")/.." && pwd)/models"
echo model >"$(cd "$(dirname "$0")/.." && pwd)/models/m.onnx"
EOF
echo '{}' >"$src/src/Bullseye.Ai.Inference/models.json"
printf 'BULLSEYE_VERSION=\nTZ=UTC\n# BULLSEYE_CERT_ADDRESSES=\n' >"$src/deploy/.env.example"
# A version from the calling shell must not stand in for the one lan.sh gives.
unset BULLSEYE_VERSION
git -C "$src" init -q -b main
git -C "$src" -c core.autocrlf=false add -A
git -C "$src" -c user.name=t -c user.email=t@example.invalid commit -q -m test
sha="$(git -C "$src" rev-parse HEAD)"
# An update deploys what is merged, origin/main: the commit after it here, not pushed, must never reach a machine.
git clone -q --bare "$src" "$work/origin.git"
git -C "$src" remote add origin "$work/origin.git"
git -C "$src" -c user.name=t -c user.email=t@example.invalid commit -q --allow-empty -m "not merged"
echo "tester@secretbox.example" >"$src/deploy/machine.secret"
echo "PRIVATE-KEY-TEXT" >"$src/deploy/key.secret"
old=1111111111111111111111111111111111111111

# box <name>: a fresh machine that runs an earlier commit: its src (commit $old) and .env are there.
box() {
  export STUB="$work/$1"
  rm -rf "$STUB"
  mkdir -p "$STUB/home/bullseye-lan/src/deploy"
  echo "$old" >"$STUB/home/bullseye-lan/src/COMMIT"
  echo "TZ=UTC" >"$STUB/home/bullseye-lan/.env"
  : >"$STUB/log"
}
# run <args>...: runs lan.sh; its exit code in $rc, its output (both streams) in $STUB/out.
run() {
  bash "$src/deploy/lan.sh" "$@" >"$STUB/out" 2>&1
  rc=$?
  cat "$STUB/out" >>"$work/all-output"
}
commit_there() { cat "$STUB/home/bullseye-lan/src/COMMIT" 2>/dev/null; }
up_line() { grep "^compose up" "$STUB/log" | head -n 1; }

# start: compose up leaves the container created (the 2026-11-16 incident): non-zero, the state and the start hint.
box start-created
echo created >"$STUB/up_leaves"
run start
if [ "$rc" -ne 0 ] && grep -q "the box is NOT running (state: created); start it with: bash deploy/lan.sh start" "$STUB/out"; then
  pass "start, container left created: non-zero with the start hint"
else fail "start, container left created" "rc=$rc $(cat "$STUB/out")"; fi

# start: healthy at once; up ran detached (setsid) with the default wait of 300 s.
box start-healthy
run start
if [ "$rc" -eq 0 ] && grep -q "the box is running (running, healthy)" "$STUB/out" && grep -q "^setsid" "$STUB/log" \
  && [ "$(up_line)" = "compose up --no-build --pull never --detach --wait --wait-timeout 300" ]; then
  pass "start, healthy: detached up, wait 300, zero"
else fail "start, healthy" "rc=$rc log=$(tr '\n' ';' <"$STUB/log") $(cat "$STUB/out")"; fi

# start: the healthcheck is still starting twice, then healthy: it waits.
box start-waits
printf 'running starting\nrunning starting\nrunning healthy\n' >"$STUB/up_leaves"
run start
if [ "$rc" -eq 0 ] && [ "$(grep -c '^inspect$' "$STUB/log")" -eq 3 ]; then
  pass "start, healthy after the start period: waits, zero"
else fail "start, waits" "rc=$rc inspects=$(grep -c '^inspect$' "$STUB/log") $(cat "$STUB/out")"; fi

# start: unhealthy: fails once the start period and one interval (160 s, 3 s a check) have passed, before the 300 s wait.
box start-unhealthy
echo "running unhealthy" >"$STUB/up_leaves"
run start
n="$(grep -c '^inspect$' "$STUB/log")"
if [ "$rc" -ne 0 ] && grep -q "the box is NOT healthy (state: running, unhealthy)" "$STUB/out" && [ "$n" -ge 54 ] && [ "$n" -le 56 ]; then
  pass "start, unhealthy: non-zero after the start period and one interval"
else fail "start, unhealthy" "rc=$rc inspects=$n $(cat "$STUB/out")"; fi

# The wait: anything but digits fails here, before the machine is contacted; it is kept within 300 to 1800.
box wait-invalid
BULLSEYE_LAN_WAIT='1; touch pwned' run start
if [ "$rc" -ne 0 ] && grep -q "BULLSEYE_LAN_WAIT must be a number of seconds" "$STUB/out" && [ ! -f "$STUB/ssh.log" ]; then
  pass "wait, not a number: refused before the machine is contacted"
else fail "wait, not a number" "rc=$rc $(cat "$STUB/out")"; fi
box wait-capped
BULLSEYE_LAN_WAIT=99999 run start
a="$(up_line)"
box wait-floor
BULLSEYE_LAN_WAIT=010 run start
b="$(up_line)"
if [ "${a##* }" = 1800 ] && [ "${b##* }" = 300 ]; then
  pass "wait: capped at 1800, at least 300"
else fail "wait bounds" "capped: $a; floor: $b"; fi

# update, healthy: the new commit's src is in place, src.new and src.prev gone, the image loaded before compose up, zero.
box update-healthy
rm -f "$STUB/home/bullseye-lan/.env"
run update
if [ "$rc" -eq 0 ] && [ "$(commit_there)" = "$sha" ] && [ ! -e "$STUB/home/bullseye-lan/src.new" ] && [ ! -e "$STUB/home/bullseye-lan/src.prev" ] \
  && [ "$(grep -e '^load' -e '^compose up' "$STUB/log" | tr '\n' ' ')" = "load compose up --no-build --pull never --detach --remove-orphans --wait --wait-timeout 300 " ] \
  && grep -q "the box is running (running, healthy)" "$STUB/out" && grep -q "^BULLSEYE_CERT_ADDRESSES=secretbox.example" "$STUB/home/bullseye-lan/.env"; then
  pass "update, healthy: new src, earlier one removed, image loaded before up, zero"
else fail "update, healthy" "rc=$rc commit=$(commit_there) log=$(tr '\n' ';' <"$STUB/log") $(cat "$STUB/out")"; fi
# The .env a first update makes names the LAN version too, so compose run by hand on the machine reads the compose file.
if grep -qx "BULLSEYE_VERSION=0.0.0-lan" "$STUB/home/bullseye-lan/.env"; then pass "update: a new .env names the LAN version"
else fail "update: a new .env names the LAN version" "$(cat "$STUB/home/bullseye-lan/.env")"; fi

# test_compose_calls_carry_bullseye_version: the base compose file's image line needs BULLSEYE_VERSION, and Compose reads it
# before the LAN file replaces the image, so every compose call on the machine reads 0.0.0-lan from an env file lan.sh writes,
# given after .env so that it wins over a version there: update (built here and there), start, status, logs and down. Through
# sudo it is exactly "sudo docker compose ... --env-file ...", with no env command, so a sudoers rule for docker alone works.
# The machine's .env is left as it is.
versions_all_lan() { [ -s "$STUB/versions" ] && ! grep -qvx '0.0.0-lan' "$STUB/versions"; }
compose_versions_ok=1
compose_versions_seen=""
for build in here remote; do
  for sudo in 0 1; do
    box "versions-$build-$sudo"
    printf 'TZ=UTC\nBULLSEYE_VERSION=9.9.9\n' >"$STUB/home/bullseye-lan/.env"
    if [ "$build" = remote ]; then export BULLSEYE_LAN_BUILD=remote; else unset BULLSEYE_LAN_BUILD; fi
    if [ "$sudo" = 1 ]; then export BULLSEYE_LAN_SUDO=1; else unset BULLSEYE_LAN_SUDO; fi
    for command in update status logs start down; do
      run "$command"
      versions_all_lan || { compose_versions_ok=0; compose_versions_seen="$compose_versions_seen $build/sudo=$sudo/$command: $(tr '\n' ' ' <"$STUB/versions" 2>/dev/null)"; }
    done
    if [ "$sudo" = 1 ]; then
      compose_sudo="$(grep ' compose ' "$STUB/sudo.log" 2>/dev/null | grep -vx 'sudo docker compose version --short')"
      if [ -z "$compose_sudo" ] || grep -qv '^sudo docker compose --env-file ' <<<"$compose_sudo" || grep -q '^sudo env' "$STUB/sudo.log"; then
        compose_versions_ok=0; compose_versions_seen="$compose_versions_seen sudo ran: $(tr '\n' ';' <"$STUB/sudo.log" 2>/dev/null)"
      fi
    fi
    [ "$(cat "$STUB/home/bullseye-lan/.env")" = "$(printf 'TZ=UTC\nBULLSEYE_VERSION=9.9.9')" ] || { compose_versions_ok=0; compose_versions_seen="$compose_versions_seen .env changed"; }
  done
done
unset BULLSEYE_LAN_BUILD BULLSEYE_LAN_SUDO
if [ "$compose_versions_ok" = 1 ]; then pass "test_compose_calls_carry_bullseye_version"
else fail "test_compose_calls_carry_bullseye_version" "$compose_versions_seen"; fi

# test_env_file_first: every compose call on the running box names .env first, then the version file.
first_env_ok=1
for f in "$work"/versions-*/first_env; do
  [ -s "$f" ] && ! grep -qvx -- '--env-file .env' "$f" || { first_env_ok=0; break; }
done
if [ "$first_env_ok" = 1 ]; then pass "test_env_file_first"; else fail "test_env_file_first" "$(cat "$f" 2>/dev/null | sort -u | tr '\n' ';')"; fi

# test_version_file_written_whole: the version file is written to a temporary name and moved into place, by every writer (status
# runs without the lock), and nothing is left beside it.
box version-file
for command in update status logs start down; do run "$command"; done
if [ "$rc" -eq 0 ] && grep -q '^mv-version$' "$STUB/log" && ! grep -qE '> *\.lan-version\.env( |$|;|&)' "$STUB/ssh_commands" \
  && [ "$(cat "$STUB/home/bullseye-lan/.lan-version.env")" = "BULLSEYE_VERSION=0.0.0-lan" ] \
  && [ -z "$(find "$STUB/home/bullseye-lan" -maxdepth 1 -name '.lan-version.env.*')" ]; then
  pass "test_version_file_written_whole"
else fail "test_version_file_written_whole" "rc=$rc $(grep -o '[^&]*lan-version[^&]*' "$STUB/ssh_commands" | sort -u | tr '\n' ';')"; fi

# test_old_compose_refused_before_anything: Compose older than 2.17 cannot take two env files. update stops at once, before it
# builds, copies or changes anything on the machine, and says why.
box compose-old
echo "2.16.0" >"$STUB/compose_version"
run update
if [ "$rc" -ne 0 ] && grep -q "^lan: .*Compose 2.17" "$STUB/out" && ! grep -q -e '^build' -e '^load' -e '^compose up' -e '^compose build' "$STUB/log" \
  && [ "$(commit_there)" = "$old" ] && [ ! -e "$STUB/home/bullseye-lan/src.new" ]; then
  pass "test_old_compose_refused_before_anything"
else fail "test_old_compose_refused_before_anything" "rc=$rc log=$(tr '\n' ';' <"$STUB/log") $(cat "$STUB/out")"; fi
box compose-new
echo "v2.17.0-desktop.1" >"$STUB/compose_version"
run update
if [ "$rc" -eq 0 ]; then pass "update: Compose 2.17 with a v and a suffix is taken"; else fail "update: Compose 2.17 with a v and a suffix" "$(cat "$STUB/out")"; fi
# info names the Compose version.
box info-compose
run info
if grep -q "^compose 2.29.1$" "$STUB/out"; then pass "info: names the Compose version"; else fail "info: names the Compose version" "$(cat "$STUB/out")"; fi

# update, compose up fails and leaves the container created: non-zero, the start hint, the earlier src back, the rollback command.
box update-created
echo created >"$STUB/up_leaves"
touch "$STUB/up_fails"
run update
if [ "$rc" -ne 0 ] && grep -q "the box is NOT running (state: created); start it with: bash deploy/lan.sh start" "$STUB/out" \
  && [ "$(commit_there)" = "$old" ] && grep -q "rollback: bash deploy/lan.sh update $old" "$STUB/out"; then
  pass "update, container left created: non-zero, earlier src back, rollback command"
else fail "update, container left created" "rc=$rc commit=$(commit_there) $(cat "$STUB/out")"; fi

# update, compose up fails although the box ends up healthy: still non-zero.
box update-up-fails
touch "$STUB/up_fails"
run update
if [ "$rc" -ne 0 ] && grep -q "the start step failed, though the box is running" "$STUB/out"; then
  pass "update, up failed but box healthy: non-zero"
else fail "update, up failed but box healthy" "rc=$rc $(cat "$STUB/out")"; fi

# update, the SSH connection drops on the first three polls for compose up's end: up runs on, the update succeeds.
box update-drops
echo 3 >"$STUB/drops"
run update
if [ "$rc" -eq 0 ] && [ "$(cat "$STUB/drops")" = 0 ] && [ "$(commit_there)" = "$sha" ]; then
  pass "update, dropped polls: up detached, zero"
else fail "update, dropped polls" "rc=$rc drops=$(cat "$STUB/drops") $(cat "$STUB/out")"; fi

# update, the build here fails: the machine is contacted only to read its Compose version, its src stays.
box update-build-fails
touch "$STUB/build_fails"
run update
if [ "$rc" -ne 0 ] && [ "$(wc -l <"$STUB/ssh.log")" -eq 1 ] && grep -qx "docker compose version --short" "$STUB/ssh_commands" \
  && [ "$(commit_there)" = "$old" ] && grep -q "the build failed; nothing on the machine was changed" "$STUB/out"; then
  pass "update, local build fails: machine untouched"
else fail "update, local build fails" "rc=$rc commit=$(commit_there) $(cat "$STUB/out")"; fi

# update, loading the image there fails: no compose up, the running box's src stays.
box update-load-fails
touch "$STUB/load_fails"
run update
if [ "$rc" -ne 0 ] && ! grep -q "^compose up" "$STUB/log" && [ "$(commit_there)" = "$old" ] && grep -q "the box was not touched" "$STUB/out"; then
  pass "update, image load fails: box untouched"
else fail "update, image load fails" "rc=$rc commit=$(commit_there) log=$(tr '\n' ';' <"$STUB/log") $(cat "$STUB/out")"; fi

# update, moving src.new into place fails: src is put back, no compose up.
box update-mv-fails
touch "$STUB/mv_fails"
run update
if [ "$rc" -ne 0 ] && ! grep -q "^compose up" "$STUB/log" && [ "$(commit_there)" = "$old" ] && grep -q "putting the new compose files in place failed" "$STUB/out"; then
  pass "update, move fails: src still there, box untouched"
else fail "update, move fails" "rc=$rc commit=$(commit_there) $(cat "$STUB/out")"; fi

# update built on the machine, its build fails: no compose up, the running box's src stays.
box update-remote-build-fails
touch "$STUB/build_fails"
BULLSEYE_LAN_BUILD=remote run update
if [ "$rc" -ne 0 ] && ! grep -q "^compose up" "$STUB/log" && [ "$(commit_there)" = "$old" ] && grep -q "the build on the machine failed; the box was not touched" "$STUB/out"; then
  pass "update built there, build fails: box untouched"
else fail "update built there, build fails" "rc=$rc commit=$(commit_there) $(cat "$STUB/out")"; fi

# update built on the machine, healthy: built from src.new, then swapped and started.
box update-remote-healthy
BULLSEYE_LAN_BUILD=remote run update
if [ "$rc" -eq 0 ] && [ "$(commit_there)" = "$sha" ] && grep -q "^compose build" "$STUB/log" && [ -f "$STUB/home/bullseye-lan/src/models/m.onnx" ]; then
  pass "update built there, healthy: zero"
else fail "update built there, healthy" "rc=$rc commit=$(commit_there) $(cat "$STUB/out")"; fi

# Either way the image is built as the LAN version with the commit, so its --version reads 0.0.0-lan+<commit>.
if grep -q -- "^compose build --build-arg BULLSEYE_VERSION=0.0.0-lan --build-arg BULLSEYE_COMMIT=$sha$" "$STUB/log"; then
  box update-version-local
  run update
  if [ "$rc" -eq 0 ] && grep -q -- "^build .*--build-arg BULLSEYE_VERSION=0.0.0-lan --build-arg BULLSEYE_COMMIT=$sha " "$STUB/log"; then
    pass "update: built as 0.0.0-lan with the commit, here and there"
  else fail "version build args, built here" "rc=$rc log=$(tr '
' ';' <"$STUB/log")"; fi
else fail "version build args, built there" "log=$(tr '
' ';' <"$STUB/log")"; fi

# The lock: a healthy update takes it to copy, to load, to swap and start (where the detached up inherits it) and to clean up.
box lock-healthy
run update
if [ "$rc" -eq 0 ] && [ "$(grep -c '^flock -n -E 75 9' "$STUB/log")" -eq 3 ] && [ "$(grep -c '^flock -w 30 -E 75 9' "$STUB/log")" -eq 1 ] \
  && grep -q "^setsid fd9" "$STUB/log"; then
  pass "lock: taken for each change, held by the detached up"
else fail "lock, healthy update" "rc=$rc log=$(tr '\n' ';' <"$STUB/log")"; fi

# The lock is taken (an earlier update's compose up still runs): an update fails at once, before it copies or loads anything.
box lock-update
touch "$STUB/locked"
run update
if [ "$rc" -ne 0 ] && grep -q "an update is already running on the box" "$STUB/out" && ! grep -v '^compose version$' "$STUB/log" | grep -q -e "^load" -e "^compose" -e "^setsid" \
  && [ "$(commit_there)" = "$old" ] && [ ! -e "$STUB/home/bullseye-lan/src.new" ]; then
  pass "lock taken: update fails at once, box untouched"
else fail "lock taken, update" "rc=$rc log=$(tr '\n' ';' <"$STUB/log") $(cat "$STUB/out")"; fi

# The same for start: no second compose up.
box lock-start
touch "$STUB/locked"
run start
if [ "$rc" -ne 0 ] && grep -q "an update is already running on the box" "$STUB/out" && ! grep -q -e "^compose up" -e "^setsid" "$STUB/log"; then
  pass "lock taken: start fails at once, no second up"
else fail "lock taken, start" "rc=$rc log=$(tr '\n' ';' <"$STUB/log") $(cat "$STUB/out")"; fi

# Restoring acts only while src is still this update's: when another update replaced it, it is left alone.
box restore-guard
echo created >"$STUB/up_leaves"
printf '#!/usr/bin/env bash\necho %s >"$STUB/home/bullseye-lan/src/COMMIT"\n' 2222222222222222222222222222222222222222 >"$STUB/other"
run update
if [ "$rc" -ne 0 ] && [ "$(commit_there)" = 2222222222222222222222222222222222222222 ] && [ -d "$STUB/home/bullseye-lan/src.prev" ] \
  && ! grep -q "the earlier compose files are back in place" "$STUB/out"; then
  pass "restore: leaves another update's src alone"
else fail "restore guard" "rc=$rc commit=$(commit_there) $(cat "$STUB/out")"; fi

# status: lists stopped and created containers too (ps -a), with the commit.
box status-created
echo created >"$STUB/states"
run status
if [ "$rc" -eq 0 ] && grep -q "^compose ps -a" "$STUB/log" && grep -q "bullseye-lan-bullseye-1 created" "$STUB/out" && grep -q "commit: $old" "$STUB/out"; then
  pass "status: shows a created container and the commit"
else fail "status" "rc=$rc $(cat "$STUB/out")"; fi

# status: the version from the container's image label and the commit from src/COMMIT, read without running anything in it;
# an image built before the label says so; no container, no version.
echo "0.0.0-lan" >"$STUB/label"
run status
if [ "$rc" -eq 0 ] && grep -q "^version: 0.0.0-lan+$old$" "$STUB/out" && grep -q "^label$" "$STUB/log" && ! grep -q "^compose exec" "$STUB/log"; then
  pass "status: the version from the image label and the commit, nothing run in the container"
else fail "status version, labelled" "rc=$rc log=$(tr '
' ';' <"$STUB/log") $(cat "$STUB/out")"; fi
box status-old-image
echo "running healthy" >"$STUB/states"
run status
if [ "$rc" -eq 0 ] && grep -q "^version: older build (no version label)$" "$STUB/out" && ! grep -q "^compose exec" "$STUB/log"; then
  pass "status: an image older than the label is an older build, nothing run in it"
else fail "status version, old image" "rc=$rc log=$(tr '
' ';' <"$STUB/log") $(cat "$STUB/out")"; fi
box status-none
run status
if [ "$rc" -eq 0 ] && grep -q "^version: none (no container)$" "$STUB/out"; then
  pass "status: no container, no version"
else fail "status version, no container" "rc=$rc $(cat "$STUB/out")"; fi

# ssh writes the machine, the user and their home to standard error: what reaches the screen has placeholders.
box scrub
touch "$STUB/ssh_noise"
run status
if grep -q "Warning: added '<the machine>' for <user>; cd /home/<user>/bullseye-lan failed" "$STUB/out"; then
  pass "remote standard error scrubbed"
else fail "remote standard error scrubbed" "$(cat "$STUB/out")"; fi

# The help says when start recreates the container.
if grep -q "^#.*recreates it when" "$here/lan.sh"; then pass "start's help says when it recreates"
else fail "start's help" "no word on recreating"; fi

# Nothing printed, in any run, names the machine, its user or the key.
if grep -q -e secretbox -e tester -e PRIVATE-KEY "$work/all-output"; then
  fail "secrets" "the output names the machine, user or key: $(grep -e secretbox -e tester -e PRIVATE-KEY "$work/all-output" | head -n 3)"
else pass "no output names the machine, its user or the key"; fi

[ "$(git -C "$repo" status --porcelain 2>/dev/null || true)" = "$status_before" ] || fail "repository" "the tests changed the repository"
exit "$failed"
