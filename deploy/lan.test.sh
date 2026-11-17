#!/usr/bin/env bash
# Tests of deploy/lan.sh that need no machine and no Docker: ssh, docker and sleep are stubs on the PATH. ssh runs the remote
# command here, in a fake home; docker logs what it is asked and answers from files (the container's state after `up`). lan.sh
# runs from a throwaway git repository with a stub fetch-models.sh, so an update builds nothing and downloads nothing. They cover
# the check after an update or a start (a container left created fails with the start hint; healthy passes), that a failed build
# or image load leaves the running box's src untouched, status listing stopped containers, and that nothing printed names the
# machine or its user. Run: bash deploy/lan.test.sh
set -uo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
repo="$(cd "$here/.." && pwd)"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
failed=0
pass() { echo "PASS $1"; }
fail() { echo "FAIL $1: $2"; failed=1; }
status_before="$(git -C "$repo" status --porcelain 2>/dev/null || true)"

mkdir -p "$work/bin"
# ssh: skips its options, logs the call, and runs the rest as one command line in the fake home, with standard input passed on.
cat >"$work/bin/ssh" <<'EOF'
#!/usr/bin/env bash
while [ $# -gt 0 ]; do
  case "$1" in
    -i | -p | -o) shift 2 ;;
    *) shift; break ;;
  esac
done
echo "ssh" >>"$STUB/ssh.log"
cd "$STUB/home" && exec bash -c "$*"
EOF
# docker: logs each call to $STUB/log. build fails when $STUB/build_fails exists, load when $STUB/load_fails does. compose up
# writes the container's state ($STUB/up_leaves, default "running healthy") to $STUB/states and fails when $STUB/up_fails
# exists. inspect answers the first line of $STUB/states and drops it while more than one is left.
cat >"$work/bin/docker" <<'EOF'
#!/usr/bin/env bash
case "$1" in
  build) echo "build" >>"$STUB/log"; [ ! -f "$STUB/build_fails" ] ;;
  save) echo "image bytes" ;;
  load) cat >/dev/null; echo "load" >>"$STUB/log"; [ ! -f "$STUB/load_fails" ] ;;
  images | image) exit 0 ;;
  inspect)
    echo "inspect" >>"$STUB/log"
    [ -f "$STUB/states" ] || exit 1
    head -n 1 "$STUB/states"
    if [ "$(wc -l <"$STUB/states")" -gt 1 ]; then tail -n +2 "$STUB/states" >"$STUB/states.next"; mv "$STUB/states.next" "$STUB/states"; fi ;;
  compose)
    shift
    while [ $# -gt 0 ]; do
      case "$1" in
        --env-file | -f) shift 2 ;;
        *) break ;;
      esac
    done
    echo "compose $*" >>"$STUB/log"
    case "$1" in
      up)
        if [ -f "$STUB/up_leaves" ]; then cp "$STUB/up_leaves" "$STUB/states"; else echo "running healthy" >"$STUB/states"; fi
        [ ! -f "$STUB/up_fails" ] ;;
      ps)
        if [ "${*#*-q}" != "$*" ]; then [ -f "$STUB/states" ] && echo 0123456789ab; exit 0; fi
        echo "NAME STATUS"; [ -f "$STUB/states" ] && echo "bullseye-lan-bullseye-1 $(head -n 1 "$STUB/states")"; exit 0 ;;
      build) [ ! -f "$STUB/build_fails" ] ;;
    esac ;;
esac
EOF
printf '#!/usr/bin/env bash\nexit 0\n' >"$work/bin/sleep"
chmod +x "$work/bin/ssh" "$work/bin/docker" "$work/bin/sleep"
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
printf 'TZ=UTC\n# BULLSEYE_CERT_ADDRESSES=\n' >"$src/deploy/.env.example"
git -C "$src" init -q
git -C "$src" -c core.autocrlf=false add -A
git -C "$src" -c user.name=t -c user.email=t@example.invalid commit -q -m test
sha="$(git -C "$src" rev-parse HEAD)"
echo "tester@secretbox.example" >"$src/deploy/machine.secret"
echo "PRIVATE-KEY-TEXT" >"$src/deploy/key.secret"

# box <name>: a fresh machine that runs an earlier commit: its src (commit "old") and .env are there.
box() {
  export STUB="$work/$1"
  rm -rf "$STUB"
  mkdir -p "$STUB/home/bullseye-lan/src/deploy"
  echo old >"$STUB/home/bullseye-lan/src/COMMIT"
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

# start: compose up leaves the container created (the 2026-11-16 incident): non-zero, the state and the start hint.
box start-created
echo created >"$STUB/up_leaves"
run start
if [ "$rc" -ne 0 ] && grep -q "the box is NOT running (state: created); start it with: bash deploy/lan.sh start" "$STUB/out"; then
  pass "start, container left created: non-zero with the start hint"
else fail "start, container left created" "rc=$rc $(cat "$STUB/out")"; fi

# start: healthy at once.
box start-healthy
run start
if [ "$rc" -eq 0 ] && grep -q "the box is running (running, healthy)" "$STUB/out" && grep -q "compose up --detach --no-build --pull never" "$STUB/log"; then
  pass "start, healthy: zero"
else fail "start, healthy" "rc=$rc $(cat "$STUB/out")"; fi

# start: the healthcheck is still starting twice, then healthy: it waits.
box start-waits
printf 'running starting\nrunning starting\nrunning healthy\n' >"$STUB/up_leaves"
run start
if [ "$rc" -eq 0 ] && [ "$(grep -c inspect "$STUB/log")" -eq 3 ]; then
  pass "start, healthy after the start period: waits, zero"
else fail "start, waits" "rc=$rc inspects=$(grep -c inspect "$STUB/log") $(cat "$STUB/out")"; fi

# start: never healthy within the wait: non-zero, says not healthy.
box start-unhealthy
echo "running unhealthy" >"$STUB/up_leaves"
BULLSEYE_LAN_WAIT=0 run start
if [ "$rc" -ne 0 ] && grep -q "the box is NOT healthy after 0s (state: running, unhealthy)" "$STUB/out"; then
  pass "start, never healthy: non-zero"
else fail "start, never healthy" "rc=$rc $(cat "$STUB/out")"; fi

# update, healthy: the new commit's src is in place, src.new gone, the image loaded before compose up, zero.
box update-healthy
rm -f "$STUB/home/bullseye-lan/.env"
run update
if [ "$rc" -eq 0 ] && [ "$(commit_there)" = "$sha" ] && [ ! -e "$STUB/home/bullseye-lan/src.new" ] \
  && [ "$(grep -n -e '^load' -e '^compose up' "$STUB/log" | cut -d: -f2 | tr '\n' ' ')" = "load compose up --no-build --pull never --detach --remove-orphans --wait --wait-timeout 180 " ] \
  && grep -q "the box is running (running, healthy)" "$STUB/out" && grep -q "^BULLSEYE_CERT_ADDRESSES=secretbox.example" "$STUB/home/bullseye-lan/.env"; then
  pass "update, healthy: new src, image loaded before up, zero"
else fail "update, healthy" "rc=$rc commit=$(commit_there) log=$(tr '\n' ';' <"$STUB/log") $(cat "$STUB/out")"; fi

# update, compose up fails and leaves the container created: non-zero with the start hint.
box update-created
echo created >"$STUB/up_leaves"
touch "$STUB/up_fails"
run update
if [ "$rc" -ne 0 ] && grep -q "the box is NOT running (state: created); start it with: bash deploy/lan.sh start" "$STUB/out"; then
  pass "update, container left created: non-zero with the start hint"
else fail "update, container left created" "rc=$rc $(cat "$STUB/out")"; fi

# update, compose up fails although the box ends up healthy: still non-zero.
box update-up-fails
touch "$STUB/up_fails"
run update
if [ "$rc" -ne 0 ] && grep -q "the start step failed, though the box is running" "$STUB/out"; then
  pass "update, up failed but box healthy: non-zero"
else fail "update, up failed but box healthy" "rc=$rc $(cat "$STUB/out")"; fi

# update, the build here fails: the machine is never contacted, its src stays.
box update-build-fails
touch "$STUB/build_fails"
run update
if [ "$rc" -ne 0 ] && [ ! -f "$STUB/ssh.log" ] && [ "$(commit_there)" = old ] && grep -q "the build failed; nothing on the machine was changed" "$STUB/out"; then
  pass "update, local build fails: machine untouched"
else fail "update, local build fails" "rc=$rc commit=$(commit_there) $(cat "$STUB/out")"; fi

# update, loading the image there fails: no compose up, the running box's src stays.
box update-load-fails
touch "$STUB/load_fails"
run update
if [ "$rc" -ne 0 ] && ! grep -q "^compose up" "$STUB/log" && [ "$(commit_there)" = old ] && grep -q "the box was not touched" "$STUB/out"; then
  pass "update, image load fails: box untouched"
else fail "update, image load fails" "rc=$rc commit=$(commit_there) log=$(tr '\n' ';' <"$STUB/log") $(cat "$STUB/out")"; fi

# update built on the machine, its build fails: no compose up, the running box's src stays.
box update-remote-build-fails
touch "$STUB/build_fails"
BULLSEYE_LAN_BUILD=remote run update
if [ "$rc" -ne 0 ] && ! grep -q "^compose up" "$STUB/log" && [ "$(commit_there)" = old ] && grep -q "the build on the machine failed; the box was not touched" "$STUB/out"; then
  pass "update built there, build fails: box untouched"
else fail "update built there, build fails" "rc=$rc commit=$(commit_there) $(cat "$STUB/out")"; fi

# update built on the machine, healthy: built from src.new, then swapped and started.
box update-remote-healthy
BULLSEYE_LAN_BUILD=remote run update
if [ "$rc" -eq 0 ] && [ "$(commit_there)" = "$sha" ] && grep -q "^compose build" "$STUB/log" && [ -f "$STUB/home/bullseye-lan/src/models/m.onnx" ]; then
  pass "update built there, healthy: zero"
else fail "update built there, healthy" "rc=$rc commit=$(commit_there) $(cat "$STUB/out")"; fi

# status: lists stopped and created containers too (ps -a), with the commit.
box status-created
echo created >"$STUB/states"
run status
if [ "$rc" -eq 0 ] && grep -q "^compose ps -a" "$STUB/log" && grep -q "bullseye-lan-bullseye-1 created" "$STUB/out" && grep -q "commit: old" "$STUB/out"; then
  pass "status: shows a created container and the commit"
else fail "status" "rc=$rc $(cat "$STUB/out")"; fi

# Nothing printed, in any run, names the machine, its user or the key.
if grep -q -e secretbox -e tester -e PRIVATE-KEY "$work/all-output"; then
  fail "secrets" "the output names the machine, user or key"
else pass "no output names the machine, its user or the key"; fi

[ "$(git -C "$repo" status --porcelain 2>/dev/null || true)" = "$status_before" ] || fail "repository" "the tests changed the repository"
exit "$failed"
