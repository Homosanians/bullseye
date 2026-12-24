#!/usr/bin/env bash
# Tests of deploy/updater/updater.sh that need no Docker, no network and no root: docker, curl, cosign, sleep, chown, chmod and
# stat are stubs on the PATH. curl serves a fake release from a folder (sha256sum is the real one, so the checksums are really
# checked); docker logs what it is asked, answers the update gate from files, and plays the new release migrating the
# database when it starts it. The install folder, the data volume and the updates volume are folders of a throwaway work
# directory under .superpowers/ci, never the system's temporary folder. Each case runs the updater once (--once).
# They cover: a request checked strictly (only a version may be asked for) and handled once; the release's files and image
# checked before anything stops; the gate's preflight and snapshot before the stop; the backup and what it leaves out; the
# switch; the gate after it; the rollback (the database restored before the earlier release starts, the logs of the newer
# one removed, owner and mode kept, the recordings index moved aside only when its schema changed); the resume after a crash;
# the old image removed by digest; the self-update after a pass only; and what is never deleted.
# Run: bash deploy/updater/updater.test.sh
set -uo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
repo="$(cd "$here/../.." && pwd)"
script="$here/updater.sh"
mkdir -p "$repo/.superpowers/ci"
work="$(mktemp -d "$repo/.superpowers/ci/updater-test.XXXXXX")"
trap 'rm -rf "$work"' EXIT
failed=0
pass() { echo "PASS $1"; }
fail() { echo "FAIL $1: $2"; failed=1; }
status_before="$(git -C "$repo" status --porcelain 2>/dev/null || true)"
[ -f "$script" ] || { echo "FAIL there is no $script"; exit 1; }
image_repo="ghcr.io/homosanians/bullseye"
new_digest="sha256:$(printf '%064d' 0 | tr 0 a)"
updater_digest="sha256:$(printf '%064d' 0 | tr 0 b)"
old_digest="sha256:$(printf '%064d' 0 | tr 0 c)"
old_image_id="sha256:$(printf '%064d' 0 | tr 0 d)"
id1="01JD3M5X0A7Q8R9S0T1V2W3X4Y"
id2="01JD3M5X0A7Q8R9S0T1V2W3X4Z"
real_chmod="$(command -v chmod)"
real_stat="$(command -v stat)"
real_sleep="$(command -v sleep)"

mkdir -p "$work/bin"
# docker: logs every call to $STUB/log, and what compose does to $STUB/events with the version .env names at that moment and
# the database's content. compose up of the target version plays the new release: it migrates the database (NEW) and leaves a
# log beside it (control.sqlite-wal); $STUB/crash_at_up blocks there instead, so the test can kill the updater mid-switch.
# exec answers the gate: preflight exits $STUB/preflight_rc (0), snapshot prints one camera, verify <v> fails when
# $STUB/verify_fails_<v> exists; the media core's release facts say index $STUB/index_from (1); the update token in /data is
# $STUB/token (TOKEN, as the fake data volume's). pull, tag, run log only;
# image inspect answers the pulled digest ($STUB/wrong_digest: another) and the earlier image's tags ($STUB/old_tags) and
# digests.
cat >"$work/bin/docker" <<'EOF'
#!/usr/bin/env bash
echo "docker $*" >>"$STUB/log"
version() { sed -n 's/^BULLSEYE_VERSION=//p' "$STUB/install/.env" | tr -d '\r'; }
case "$1" in
  compose)
    shift
    while [ $# -gt 0 ]; do
      case "$1" in --project-directory | --file | -f | --project-name | -p | --env-file) shift 2 ;; *) break ;; esac
    done
    sub="$1"; shift
    case "$sub" in
      ps) cat "$STUB/cid" 2>/dev/null || echo 0123456789abcdef ;;
      stop)
        echo "stop $* version=$(version)" >>"$STUB/events"
        if [ -f "$STUB/crash_at_stop" ]; then echo $$ >"$STUB/blocked"; while :; do "$REAL_SLEEP" 1; done; fi ;;
      up)
        echo "up $* version=$(version) data=$(cat "$STUB/data/control.sqlite")" >>"$STUB/events"
        if [ "$(version)" = "$(cat "$STUB/to")" ]; then
          if [ -f "$STUB/crash_at_up" ]; then
            echo $$ >"$STUB/blocked"
            while :; do "$REAL_SLEEP" 1; done
          fi
          printf NEW >"$STUB/data/control.sqlite"
          printf NEWLOG >"$STUB/data/control.sqlite-wal"
        fi ;;
      run) echo "run $* version=$(version)" >>"$STUB/events" ;;
      *) echo "compose $sub $*" >>"$STUB/events" ;;
    esac ;;
  exec)
    case "$*" in
      *"--update-check preflight "*)
        rc="$(cat "$STUB/preflight_rc" 2>/dev/null || echo 0)"
        echo "preflight" >>"$STUB/events"
        echo "{\"pass\":$([ "$rc" = 0 ] && echo true || echo false),\"refused\":[]}"
        exit "$rc" ;;
      *"--update-check snapshot"*) echo "snapshot" >>"$STUB/events"; echo '{"version":"0.1.0+abc1234","recording":["01JD3M5X0A7Q8R9S0T1V2W3X50"]}' ;;
      *"--update-check verify "*)
        v="$(sed 's/.*--update-check verify \([^ ]*\).*/\1/' <<<"$*")"
        echo "verify $v" >>"$STUB/events"
        if [ -f "$STUB/verify_fails_$v" ]; then echo '{"pass":false,"failed":["media-core"]}'; exit 1; fi
        echo '{"pass":true,"failed":[]}' ;;
      *"Bullseye.Media.Host.dll --release-facts"*) echo "{\"index\":$(cat "$STUB/index_from" 2>/dev/null || echo 1)}" ;;
      *"cat /data/run/update-token"*) cat "$STUB/token" 2>/dev/null || printf TOKEN ;;
      *) exit 1 ;;
    esac ;;
  inspect) echo "$OLD_IMAGE_ID" ;;
  image)
    ref="${*: -1}"
    case "$2" in
      inspect)
        case "$*" in
          *RepoDigests*)
            if [ "$ref" = "$OLD_IMAGE_ID" ]; then echo "$IMAGE_REPO@$OLD_DIGEST"
            elif [ -f "$STUB/wrong_digest" ]; then echo "${ref%@*}@sha256:$(printf '%064d' 0 | tr 0 e)"
            else echo "$ref"; fi ;;
          *RepoTags*) if [ -f "$STUB/old_tags" ]; then cat "$STUB/old_tags"; else echo "$IMAGE_REPO:0.1.0"; fi ;;
        esac ;;
      rm) echo "image rm ${*:3}" >>"$STUB/events" ;;
    esac ;;
  pull | tag) ;;
  run) echo "run $*" >>"$STUB/events" ;;
  *) echo "docker $*" >>"$STUB/events" ;;
esac
EOF
# curl: serves $STUB/release/<name> for .../releases/download/v<version>/<name> of the version in $STUB/to; a file not served is
# a 404 (printed when asked with -w '%{http_code}', else exit 22 as --fail does).
cat >"$work/bin/curl" <<'EOF'
#!/usr/bin/env bash
out="" write="" url=""
while [ $# -gt 0 ]; do
  case "$1" in
    -o | --output) out="$2"; shift 2 ;;
    -w | --write-out) write="$2"; shift 2 ;;
    --proto | --proto-redir | --retry | --max-time | --connect-timeout) shift 2 ;;
    -*) shift ;;
    *) url="$1"; shift ;;
  esac
done
echo "curl $url" >>"$STUB/log"
name="${url##*/}" version="${url%/*}"; version="${version##*/v}"
case "$url" in
  https://github.com/Homosanians/bullseye/releases/download/v*/*)
    if [ "$version" != "$(cat "$STUB/to")" ] || [ ! -f "$STUB/release/$name" ]; then
      [ "$write" = '%{http_code}' ] && { echo 404; exit 0; }
      exit 22
    fi
    cp "$STUB/release/$name" "$out"
    [ "$write" != '%{http_code}' ] || echo 200 ;;
  *) exit 22 ;;
esac
EOF
# cosign: logs; verify-blob fails with $STUB/blob_bad, verify (an image) with $STUB/image_bad.
cat >"$work/bin/cosign" <<'EOF'
#!/usr/bin/env bash
echo "cosign $*" >>"$STUB/log"
case "${1:-}" in
  verify-blob) [ ! -f "$STUB/blob_bad" ] ;;
  verify) [ ! -f "$STUB/image_bad" ] ;;
esac
EOF
# sleep: no time passes. chown logs (a test is not root). chmod logs, then does it. stat answers the owner and mode the
# container's files have (1654:1654, 600) for the fake data volume; anything else is the real stat.
printf '#!/usr/bin/env bash\nexit 0\n' >"$work/bin/sleep"
printf '#!/usr/bin/env bash\necho "chown $*" >>"$STUB/log"\n' >"$work/bin/chown"
cat >"$work/bin/chmod" <<'EOF'
#!/usr/bin/env bash
echo "chmod $*" >>"$STUB/log"
"$REAL_CHMOD" "$@" 2>/dev/null || true
EOF
cat >"$work/bin/stat" <<'EOF'
#!/usr/bin/env bash
if [ "${1:-}" = -c ] && [ "${2:-}" = '%u:%g:%a' ] && [ "${3:-}" = "$STUB/install/.env" ] && [ -f "$STUB/crash_at_env" ]; then
  echo $$ >"$STUB/blocked"; while :; do "$REAL_SLEEP" 1; done
fi
if [ "${1:-}" = -c ] && [ "${2:-}" = '%u:%g:%a' ]; then
  case "$3" in "$STUB/data/"* | "$STUB/data/backups/"*) echo "1654:1654:600"; exit 0 ;; esac
fi
# A file the case marks foreign_<name> is owned by someone else (the app, uid 1654): the updater must not act on it.
if [ "${1:-}" = -c ] && [ "${2:-}" = '%u' ] && [ -n "${3:-}" ] && [ -f "$STUB/foreign_${3##*/}" ]; then echo 1654; exit 0; fi
# $STUB/crash_at_hold: the updater blocks when it looks at backups.ledger once the journal says an update ended interrupted or failed,
# so a test can kill it between that journal and the hold of the backup.
if [ "${1:-}" = -c ] && [ "${2:-}" = '%u' ] && [ "${3##*/}" = backups.ledger ] && [ -f "$STUB/crash_at_hold" ] \
  && grep -qE '"state":"(interrupted|failed)"' "$STUB/updates/journal.json" 2>/dev/null; then
  echo $$ >"$STUB/blocked"; while :; do "$REAL_SLEEP" 1; done
fi
exec "$REAL_STAT" "$@"
EOF
# rm: a recursive remove is logged (with the folder it ran in) and blocks with $STUB/crash_at_rm, so a test can kill the updater
# halfway through removing an old backup; anything else is the real rm.
cat >"$work/bin/rm" <<'EOF'
#!/usr/bin/env bash
case " $* " in
  *" -r "* | *" -rf "* | *" -fr "* | *" -R "*)
    echo "rm $* in $(pwd -P)" >>"$STUB/log"
    if [ -f "$STUB/crash_at_rm" ]; then echo $$ >"$STUB/blocked"; while :; do "$REAL_SLEEP" 1; done; fi ;;
esac
exec "$REAL_RM" "$@"
EOF
"$real_chmod" +x "$work"/bin/*
real_rm="$(command -v rm)"
export REAL_RM="$real_rm" REAL_CHMOD="$real_chmod" REAL_STAT="$real_stat" REAL_SLEEP="$real_sleep" IMAGE_REPO="$image_repo" OLD_DIGEST="$old_digest" OLD_IMAGE_ID="$old_image_id"

# release.json as the release job writes it (deploy/release/make-release-json.sh): one key per line.
release_json() { # release_json <version> <index schema> [image] [updaterDigest, quoted, or null]
  local ud="${4:-}"
  [ -n "$ud" ] || ud="\"$updater_digest\""
  cat >"$STUB/release/release.json" <<EOF
{
  "version": "$1",
  "channel": "stable",
  "published": "2026-12-01T00:00:00Z",
  "image": "${3:-$image_repo}",
  "digest": "$new_digest",
  "updaterDigest": $ud,
  "minUpgradeFrom": "0.0.0",
  "compose": 1,
  "schemas": { "control": 31, "index": $2 },
  "contracts": { "api": "v1", "mediaControl": 1, "aiHost": 1 },
  "breaking": false,
  "notes": "https://github.com/Homosanians/bullseye/releases/tag/v$1"
}
EOF
  (cd "$STUB/release" && sha256sum release.json >SHA256SUMS)
  echo '{"mediaType":"application/vnd.dev.sigstore.bundle.v0.3+json"}' >"$STUB/release/SHA256SUMS.sigstore.json"
}

# A fresh case: Bullseye 0.1.0 installed and running, release 0.2.0 served, and a request for it.
box() {
  export STUB="$work/case-$1"
  mkdir -p "$STUB/release" "$STUB/install" "$STUB/updates" "$STUB/data/keys" "$STUB/data/models" "$STUB/data/run" \
    "$STUB/data/backups/kept-by-hand"
  : >"$STUB/log"; : >"$STUB/events"
  echo 0.2.0 >"$STUB/to"
  cp "$repo/deploy/docker-compose.yml" "$STUB/install/docker-compose.yml"
  printf 'TZ=UTC\nBULLSEYE_VERSION=0.1.0\nCOMPOSE_PROFILES=updater\n' >"$STUB/install/.env"
  printf OLD >"$STUB/data/control.sqlite"
  printf KEY >"$STUB/data/keys/server.key"
  printf MODEL >"$STUB/data/models/detector.onnx"
  printf TOKEN >"$STUB/data/run/update-token"
  printf BAK >"$STUB/data/control.sqlite.v30.bak"
  printf MINE >"$STUB/data/backups/kept-by-hand/note.txt"
  release_json 0.2.0 1
  request "$id1" 0.2.0
}
request() { # request <id> <target> [extra JSON members]
  printf '{"id":"%s","target":"%s","requestedBy":"0123456789abcdef0123456789abcdef","at":"2026-11-26T03:00:00Z"%s}\n' "$1" "$2" "${3:-}" \
    >"$STUB/updates/request.json"
}
run() { # run [env assignments...]: one pass of the updater
  env PATH="$work/bin:$PATH" BULLSEYE_INSTALL_DIR="$STUB/install" BULLSEYE_DATA_DIR="$STUB/data" BULLSEYE_UPDATES_DIR="$STUB/updates" \
    BULLSEYE_UPDATE_WAIT=300 BULLSEYE_UPDATER_VERSION=0.1.0 BULLSEYE_IMAGE_REPO="$image_repo" COMPOSE_PROJECT_NAME=bullseye \
    "$@" bash "$script" --once >"$STUB/out" 2>&1
  rc=$?
}
state() { sed -n 's/.*"state":"\([a-z-]*\)".*/\1/p' "$STUB/updates/status.json" 2>/dev/null; }
env_version() { sed -n 's/^BULLSEYE_VERSION=//p' "$STUB/install/.env" | tr -d '\r'; }
backup_dir() { echo "$STUB/data/backups/update-0.1.0-to-0.2.0-$1"; }
events() { cat "$STUB/events"; }
line_no() { grep -n -m1 -- "$1" "$STUB/events" | cut -d: -f1; }
no_stop() { ! grep -q '^stop ' "$STUB/events"; }
show() { echo "rc=$rc state=$(state) env=$(env_version) | $(tr '\n' ';' <"$STUB/events") | $(tr '\n' ' ' <"$STUB/out" | cut -c1-600)"; }

# --- The happy path ---------------------------------------------------------------------------------------------------------
# test_happy_path_switches_and_reports_done
box happy
run
if [ "$rc" -eq 0 ] && [ "$(state)" = "done" ] && [ "$(env_version)" = 0.2.0 ] && grep -qE '^# .*BULLSEYE_VERSION=0\.1\.0' "$STUB/install/.env" \
  && grep -q '"from":"0.1.0"' "$STUB/updates/status.json" && grep -q '"to":"0.2.0"' "$STUB/updates/status.json" \
  && grep -q "\"id\":\"$id1\"" "$STUB/updates/status.json"; then
  pass "happy path: done, .env names 0.2.0 and keeps 0.1.0 as a comment"
else fail "happy path" "$(show)"; fi
# The gate's preflight and snapshot come before the stop, the stop before the backup's switch and the start.
if [ -n "$(line_no preflight)" ] && [ -n "$(line_no snapshot)" ] && [ -n "$(line_no '^stop ')" ] \
  && [ "$(line_no preflight)" -lt "$(line_no snapshot)" ] && [ "$(line_no snapshot)" -lt "$(line_no '^stop ')" ] \
  && [ "$(line_no '^stop ')" -lt "$(line_no 'version=0.2.0 data=OLD')" ] && grep -q '^verify 0.2.0' "$STUB/events"; then
  pass "preflight, then snapshot, then stop, then the new release, then its gate"
else fail "step order" "$(show)"; fi
if grep -q '^up .*--no-deps' "$STUB/events" && grep -q '^up .*--pull never' "$STUB/events" && grep -q '^up .* bullseye ' "$STUB/events"; then
  pass "only the bullseye service is started, from the image already pulled"
else fail "up flags" "$(grep '^up' "$STUB/events")"; fi
if grep -qF "docker pull --quiet $image_repo@$new_digest" "$STUB/log" && grep -qF "docker tag $image_repo@$new_digest $image_repo:0.2.0" "$STUB/log"; then
  pass "the release's image is pulled by its digest and tagged as its version"
else fail "pull by digest" "$(grep -E 'pull|tag' "$STUB/log")"; fi
if grep -qF "cosign verify-blob" "$STUB/log" && grep -qF "cosign verify " "$STUB/log" \
  && grep -qF -- "--certificate-identity-regexp ^https://github\\.com/Homosanians/bullseye/\\.github/workflows/publish\\.yml@refs/tags/v" "$STUB/log"; then
  pass "the checksums' and the image's signatures are checked against the release workflow"
else fail "signatures" "$(grep cosign "$STUB/log")"; fi
if [ -f "$STUB/updates/updater.json" ] && grep -q '"version":"0.1.0"' "$STUB/updates/updater.json"; then pass "the heartbeat says the updater's version"
else fail "heartbeat" "$(cat "$STUB/updates/updater.json" 2>/dev/null)"; fi
# The updates folder is made the updater's own, writable by the app's group, sticky: the app can add a request but never
# replace or remove a file the updater wrote there.
if grep -qE "^chown [0-9]+:1654 $STUB/updates\$" "$STUB/log" && grep -qE "^chmod 1775 $STUB/updates\$" "$STUB/log"; then
  pass "the updates folder is the updater's, the app's group may add to it, sticky"
else fail "updates folder" "$(grep -E 'chown|chmod' "$STUB/log" | head -5)"; fi
happy="$STUB"

# test_staging_build_after_a_release: the staging channel's builds, X.Y.Z-staging.N, are taken like a release: from the release
# before, from the build before (by number, 9 then 10), and on to the next release; an earlier build is a downgrade.
staging_box() { # staging_box <name> <installed> <target>
  box "$1"
  printf 'TZ=UTC\nBULLSEYE_VERSION=%s\nCOMPOSE_PROFILES=updater\n' "$2" >"$STUB/install/.env"
  echo "$3" >"$STUB/to"
  release_json "$3" 1
  request "$id1" "$3"
  run
}
for pair in "0.1.0 0.1.1-staging.9" "0.1.1-staging.9 0.1.1-staging.10" "0.1.1-staging.10 0.1.1" "0.1.1-staging.10 0.2.0"; do
  staging_box "staging-${pair// /-to-}" ${pair}
  if [ "$rc" -eq 0 ] && [ "$(state)" = "done" ] && [ "$(env_version)" = "${pair#* }" ] && grep -qF "cosign verify-blob" "$STUB/log"; then
    pass "staging: ${pair/ / to } is installed, its signature checked"
  else fail "staging ${pair/ / to }" "$(show)"; fi
done
staging_box staging-back 0.1.1-staging.10 0.1.0
if [ "$(state)" = refused ] && no_stop && [ "$(env_version)" = 0.1.1-staging.10 ] && grep -q 'downgrade' "$STUB/updates/status.json"; then
  pass "staging: back to the older release is refused, before anything stops"
else fail "staging back" "$(show)"; fi
STUB="$happy"

# test_backup_excludes_models_backups_run
b="$(backup_dir "$id1")"
if [ -f "$b/manifest.json" ] && [ "$(cat "$b/data/control.sqlite" 2>/dev/null)" = OLD ] && [ -f "$b/data/keys/server.key" ] \
  && [ -f "$b/data/control.sqlite.v30.bak" ] && [ ! -e "$b/data/models" ] && [ ! -e "$b/data/run" ] && [ ! -e "$b/data/backups" ] \
  && grep -q '"path":"keys/server.key"' "$b/manifest.json" && grep -qE "\"id\": ?\"$id1\"" "$b/manifest.json" \
  && grep -q "\"sha256\":\"$(printf OLD | sha256sum | cut -d' ' -f1)\"" "$b/manifest.json"; then
  pass "the backup copies the data volume without models/, backups/ and run/, with its manifest"
else fail "backup contents" "$(cd "$b" 2>/dev/null && find . | tr '\n' ' ')"; fi

# test_old_image_removed_by_digest_never_prune
if grep -qF "image rm $image_repo:0.1.0 $image_repo@$old_digest" "$STUB/events" && ! grep -qi 'prune' "$STUB/log" \
  && ! grep -qE 'image rm .*(-f|--force)' "$STUB/log"; then
  pass "the earlier image is removed by its tag and digest, never pruned or forced"
else fail "old image removal" "$(grep -iE 'rm|prune' "$STUB/log")"; fi
box old-image-kept
echo "registry.example/mine:keep" >"$STUB/old_tags"
echo "$image_repo:0.1.0" >>"$STUB/old_tags"
run
if [ "$(state)" = "done" ] && ! grep -q 'image rm' "$STUB/events"; then pass "an earlier image with a tag of someone else's is kept"
else fail "old image with another tag" "$(show)"; fi

# test_self_update_after_done_only
STUB="$happy"
selfline="$(grep '^run .*bullseye-updater' "$STUB/events" || true)"
if [ -n "$selfline" ] && grep -qF -- "up --detach --no-deps --pull never bullseye-updater" <<<"$selfline" \
  && grep -qF "$image_repo-updater@$updater_digest" <<<"$selfline" \
  && [ "$(grep -n -m1 'image rm' "$STUB/events" | cut -d: -f1)" -lt "$(grep -n -m1 '^run .*bullseye-updater' "$STUB/events" | cut -d: -f1)" ] \
  && grep -qF "docker tag $image_repo-updater@$updater_digest $image_repo-updater:0.2.0" "$STUB/log"; then
  pass "after a pass, last, the updater starts its own new image, checked by digest"
else fail "self-update" "$(show)"; fi

# test_duplicate_request_id_ignored
STUB="$happy"
: >"$STUB/events"; cp "$STUB/updates/status.json" "$STUB/status.before"
run
if [ -z "$(events)" ] && cmp -s "$STUB/status.before" "$STUB/updates/status.json" && [ "$(env_version)" = 0.2.0 ]; then
  pass "a request whose id was handled is ignored"
else fail "duplicate id" "$(show)"; fi

# --- Refusals before anything stops ------------------------------------------------------------------------------------------
refused() { # refused <name> <pattern the error names>
  if [ "$(state)" = refused ] && no_stop && [ "$(env_version)" = 0.1.0 ] && ! grep -q '^up ' "$STUB/events" \
    && grep -qiE -- "$2" "$STUB/updates/status.json"; then pass "$1"
  else fail "$1" "$(show) | $(cat "$STUB/updates/status.json" 2>/dev/null)"; fi
}
# test_cosign_failure_refuses_before_stop
box cosign-image
touch "$STUB/image_bad"; run
refused "the image's signature failing refuses, before anything stops" 'signature'
box cosign-sums
touch "$STUB/blob_bad"; run
refused "the checksums' signature failing refuses, before anything stops" 'signature'
if ! grep -q 'docker pull' "$STUB/log"; then pass "nothing is pulled when the checksums do not verify"; else fail "pull after bad sums" "$(grep pull "$STUB/log")"; fi
box unsigned
rm -f "$STUB/release/SHA256SUMS.sigstore.json"; run
refused "a release from 0.1.0 on without its signature is refused" 'sign'
box tampered
sed -i 's/"breaking": false/"breaking": false /' "$STUB/release/release.json"; run
refused "a release.json that does not match SHA256SUMS is refused" 'checksum|SHA256SUMS'
box wrong-digest
touch "$STUB/wrong_digest"; run
refused "an image pulled with another digest than the release's is refused" 'digest'
# test_refuses_other_compose_contract (the gate's preflight decides it, exit 5)
box compose
echo 5 >"$STUB/preflight_rc"; run
refused "another compose contract is refused by the gate's preflight" 'compose'
# test_refuses_min_upgrade_from_above_running (exit 4)
box min-upgrade
echo 4 >"$STUB/preflight_rc"; run
refused "a minUpgradeFrom above the running version is refused" 'min-upgrade-from'
# test_low_space_refuses_before_stop (exit 8)
box space
echo 8 >"$STUB/preflight_rc"; run
refused "too little space for the backup is refused, before anything stops" 'space'
if [ ! -e "$(backup_dir "$id1")" ]; then pass "a refusal makes no backup"; else fail "backup on refusal" "$(ls "$STUB/data/backups")"; fi
box breaking
sed -i 's/"breaking": false/"breaking": true/' "$STUB/release/release.json"
(cd "$STUB/release" && sha256sum release.json >SHA256SUMS); run
refused "a breaking release is refused, pointing to the steps by hand" 'update-by-hand'
box same
request "$id1" 0.1.0; echo 0.1.0 >"$STUB/to"; release_json 0.1.0 1; run
refused "a request for the running version is refused" 'already'
box downgrade
request "$id1" 0.0.5; echo 0.0.5 >"$STUB/to"; release_json 0.0.5 1; run
refused "an older release is refused by the updater itself, even when the gate's preflight passes" 'downgrade'
if ! grep -q curl "$STUB/log"; then pass "a downgrade is refused before anything is fetched"; else fail "downgrade fetched" "$(grep curl "$STUB/log")"; fi
box own-image
printf 'BULLSEYE_IMAGE=registry.example/other:1\n' >>"$STUB/install/.env"; run
refused "an install that names an image of its own (BULLSEYE_IMAGE) is refused" 'BULLSEYE_IMAGE'
# --- A GPU install (BULLSEYE_VARIANT) ----------------------------------------------------------------------------------------
gpu_digest="sha256:$(printf '%064d' 0 | tr 0 f)"
variant_digest() { # variant_digest <key> <value>: one more member of release.json, its checksum made again
  sed -i "s|^  \"updaterDigest\":|  \"$1\": $2,\n  \"updaterDigest\":|" "$STUB/release/release.json"
  (cd "$STUB/release" && sha256sum release.json >SHA256SUMS)
}
# test_gpu_install_takes_its_own_image
box gpu
printf 'BULLSEYE_VARIANT=openvino\n' >>"$STUB/install/.env"
variant_digest openvinoDigest "\"$gpu_digest\""
variant_digest cudaDigest null
echo "$image_repo:0.1.0-openvino" >"$STUB/old_tags"
run
if [ "$(state)" = "done" ] && grep -qF "docker pull --quiet $image_repo@$gpu_digest" "$STUB/log" \
  && grep -qF "docker tag $image_repo@$gpu_digest $image_repo:0.2.0-openvino" "$STUB/log" && ! grep -qF "$new_digest" "$STUB/log" \
  && grep -q '^BULLSEYE_VARIANT=openvino$' "$STUB/install/.env"; then
  pass "a GPU install pulls the release's image of its kind by its digest, tagged as the version with its suffix"
else fail "gpu install" "$(show) | $(grep -E 'pull|tag' "$STUB/log")"; fi
if grep -qF "image rm $image_repo:0.1.0-openvino $image_repo@$old_digest" "$STUB/events"; then
  pass "a GPU install's earlier image is removed by its suffixed tag"
else fail "gpu old image" "$(grep 'image rm' "$STUB/events")"; fi
# test_gpu_install_refused_when_the_release_has_no_image_of_its_kind
box gpu-missing
printf 'BULLSEYE_VARIANT=cuda\n' >>"$STUB/install/.env"
variant_digest openvinoDigest "\"$gpu_digest\""
variant_digest cudaDigest null
run
refused "a GPU install whose kind the release lacks is refused, never moved to the CPU image" 'no -cuda image'
if ! grep -q 'docker pull' "$STUB/log"; then pass "nothing is pulled for a release without the install's GPU image"; else fail "gpu missing pulled" "$(grep pull "$STUB/log")"; fi
box gpu-unknown
printf 'BULLSEYE_VARIANT=rocm\n' >>"$STUB/install/.env"
run
refused "an unknown BULLSEYE_VARIANT is refused" 'BULLSEYE_VARIANT'
# The data volume the updater backs up must be the one Bullseye runs on: the token Bullseye writes at each start, read on both.
box other-volume
printf OTHER >"$STUB/token"; run
refused "a data volume that is not Bullseye's /data is refused, before anything stops" 'data volume'
if [ ! -e "$(backup_dir "$id1")" ]; then pass "no backup of a volume that is not Bullseye's"; else fail "backup of another volume" "$(ls "$STUB/data/backups")"; fi

# test_only_own_project_and_repo
box other-repo
release_json 0.2.0 1 "registry.example/evil/bullseye"; run
refused "a release.json naming another image is refused" 'image'
if ! grep -q 'registry.example' "$STUB/log"; then pass "nothing of another repository is pulled or started"; else fail "other repo touched" "$(grep registry.example "$STUB/log")"; fi
if grep -E '^docker compose' "$happy/log" | grep -vqE -- '--project-name bullseye'; then
  fail "every compose call names its own project" "$(grep -E '^docker compose' "$happy/log" | grep -v -- '--project-name bullseye' | head -3)"
else pass "every compose call names its own project"; fi
if grep -E '^docker compose' "$happy/log" | grep -vqF -- "--file $happy/install/docker-compose.yml"; then
  fail "every compose call names the install's compose file" "$(grep -E '^docker compose' "$happy/log" | head -3)"
else pass "every compose call names the install's compose file"; fi

# The request: a version and nothing else; anything else is refused without a pull, a stop or a backup.
bad_request() { # bad_request <name> <file content>
  box "bad-$1"
  printf '%s' "$2" >"$STUB/updates/request.json"
  run
  if [ "$(state)" = refused ] && [ "$(env_version)" = 0.1.0 ] && ! grep -qE 'docker (pull|compose|exec|run)' "$STUB/log" \
    && ! grep -q 'curl' "$STUB/log" && [ ! -e "$STUB/data/backups/update-0.1.0-to-0.2.0-$id1" ]; then
    pass "request refused: $1"
  else fail "request refused: $1" "$(show)"; fi
}
bad_request "an image member" "{\"id\":\"$id1\",\"target\":\"0.2.0\",\"requestedBy\":\"schedule\",\"at\":\"2026-11-26T03:00:00Z\",\"image\":\"registry.example/evil:1\"}"
bad_request "a command in the target" "{\"id\":\"$id1\",\"target\":\"0.2.0; reboot\",\"requestedBy\":\"schedule\",\"at\":\"2026-11-26T03:00:00Z\"}"
bad_request "a path in the target" "{\"id\":\"$id1\",\"target\":\"../../etc\",\"requestedBy\":\"schedule\",\"at\":\"2026-11-26T03:00:00Z\"}"
bad_request "an id that is not a ULID" "{\"id\":\"../x\",\"target\":\"0.2.0\",\"requestedBy\":\"schedule\",\"at\":\"2026-11-26T03:00:00Z\"}"
# requestedBy is "schedule" or a user id as Bullseye keeps it: exactly 32 lower-case hex digits, nothing else.
bad_request "a requester that is a ULID" "{\"id\":\"$id1\",\"target\":\"0.2.0\",\"requestedBy\":\"01JD3M5X0A7Q8R9S0T1V2W3X51\",\"at\":\"2026-11-26T03:00:00Z\"}"
bad_request "a requester in upper-case hex" "{\"id\":\"$id1\",\"target\":\"0.2.0\",\"requestedBy\":\"0123456789ABCDEF0123456789ABCDEF\",\"at\":\"2026-11-26T03:00:00Z\"}"
bad_request "a requester of 33 hex digits" "{\"id\":\"$id1\",\"target\":\"0.2.0\",\"requestedBy\":\"0123456789abcdef0123456789abcdef0\",\"at\":\"2026-11-26T03:00:00Z\"}"
bad_request "a requester of 31 hex digits" "{\"id\":\"$id1\",\"target\":\"0.2.0\",\"requestedBy\":\"0123456789abcdef0123456789abcde\",\"at\":\"2026-11-26T03:00:00Z\"}"
bad_request "a member missing" "{\"id\":\"$id1\",\"target\":\"0.2.0\"}"
bad_request "not JSON" "update to 0.2.0 please"
# A request that is not one plain file of its own is refused, never opened by its name again, and never waited on.
odd_request() { # odd_request <name>: the case's request.json is made already
  timeout 60 env PATH="$work/bin:$PATH" BULLSEYE_INSTALL_DIR="$STUB/install" BULLSEYE_DATA_DIR="$STUB/data" \
    BULLSEYE_UPDATES_DIR="$STUB/updates" BULLSEYE_UPDATE_WAIT=300 BULLSEYE_UPDATER_VERSION=0.1.0 BULLSEYE_IMAGE_REPO="$image_repo" \
    COMPOSE_PROJECT_NAME=bullseye bash "$script" --once >"$STUB/out" 2>&1
  rc=$?
  if [ "$rc" -ne 124 ] && [ "$(state)" = refused ] && ! grep -qE 'docker (pull|compose|exec|run)' "$STUB/log" && ! grep -q curl "$STUB/log" \
    && [ "$(env_version)" = 0.1.0 ]; then
    pass "request refused unread: $1"
  else fail "request refused unread: $1" "$(show)"; fi
}
box symlinked-request
rm -f "$STUB/updates/request.json"
if ln -s "$STUB/install/.env" "$STUB/updates/request.json" 2>/dev/null && [ -L "$STUB/updates/request.json" ]; then
  odd_request "a symbolic link"
  if grep -q '^BULLSEYE_VERSION=0.1.0$' "$STUB/install/.env"; then pass "the link's target is untouched"; else fail "link target" "$(cat "$STUB/install/.env")"; fi
else pass "request refused unread: a symbolic link (none here)"; fi
box fifo-request
rm -f "$STUB/updates/request.json"
if mkfifo "$STUB/updates/request.json" 2>/dev/null; then odd_request "a FIFO"; else pass "request refused unread: a FIFO (none here)"; fi
box hardlink-request
cp "$STUB/updates/request.json" "$STUB/request.elsewhere"; rm -f "$STUB/updates/request.json"
if ln "$STUB/request.elsewhere" "$STUB/updates/request.json" 2>/dev/null && [ "$(stat -c %h "$STUB/updates/request.json")" -gt 1 ]; then
  odd_request "a hard link"
else pass "request refused unread: a hard link (none here)"; fi
box oversized-request
{ head -c 1 "$STUB/updates/request.json"; printf '%2000s' ""; tail -c +2 "$STUB/updates/request.json"; } >"$STUB/request.big"
mv "$STUB/request.big" "$STUB/updates/request.json"
odd_request "larger than 1024 bytes, though a valid request"
box schedule
request "$id1" 0.2.0
sed -i 's/"requestedBy":"[^"]*"/"requestedBy":"schedule"/' "$STUB/updates/request.json"; run
if [ "$(state)" = "done" ]; then pass "a request by the schedule is taken"; else fail "schedule request" "$(show)"; fi
box spaced
printf '{\n  "id": "%s",\n  "target": "0.2.0",\n  "requestedBy": "schedule",\n  "at": "2026-11-26T03:00:00.1234567+00:00"\n}\n' "$id1" \
  >"$STUB/updates/request.json"; run
if [ "$(state)" = "done" ]; then pass "a request written indented, with a fraction and an offset in its time, is taken"
else fail "indented request" "$(show)"; fi

# --- Rollback ----------------------------------------------------------------------------------------------------------------
# test_docker_healthy_but_gate_failing_rolls_back
box rollback
touch "$STUB/verify_fails_0.2.0"; run
if [ "$(state)" = rolled-back ] && [ "$(env_version)" = 0.1.0 ] && grep -q '^verify 0.1.0' "$STUB/events" \
  && grep -qi 'media-core' "$STUB/updates/status.json"; then
  pass "the gate failing (Docker healthy) rolls back to 0.1.0, saying what did not hold"
else fail "gate failing rolls back" "$(show)"; fi
# test_rollback_restores_database_before_old_image_starts
last_up="$(grep '^up ' "$STUB/events" | tail -n 1)"
if [ "$(cat "$STUB/data/control.sqlite")" = OLD ] && grep -q 'version=0.1.0 data=OLD' <<<"$last_up"; then
  pass "the database is restored before the earlier release starts"
else fail "restore before up" "$(show)"; fi
# test_restore_removes_wal_and_shm_written_after_backup
if [ ! -e "$STUB/data/control.sqlite-wal" ] && [ -f "$STUB/data/control.sqlite.v30.bak" ] && [ -f "$STUB/data/keys/server.key" ]; then
  pass "the newer release's log beside the database is removed; nothing else"
else fail "wal removal" "$(ls -A "$STUB/data" | tr '\n' ' ')"; fi
# test_restore_keeps_owner_1654_and_mode_600
if grep -qx "chown 1654:1654 $STUB/data/control.sqlite" "$STUB/log" && grep -qx "chmod 600 $STUB/data/control.sqlite" "$STUB/log" \
  && grep -qx "chown 1654:1654 $STUB/data/keys/server.key" "$STUB/log"; then
  pass "restored files keep owner 1654 and mode 600"
else fail "owner and mode" "$(grep -E '^(chown|chmod)' "$STUB/log" | grep data | head -5)"; fi
# Never deleted: the backup and its manifest, the models, other backups, files the newer release made.
if [ -f "$(backup_dir "$id1")/manifest.json" ] && [ -f "$STUB/data/models/detector.onnx" ] && [ -f "$STUB/data/backups/kept-by-hand/note.txt" ] \
  && [ -f "$STUB/data/run/update-token" ]; then
  pass "after a rollback the backup, its manifest, the models and other backups are all there"
else fail "kept after rollback" "$(find "$STUB/data" | tr '\n' ' ')"; fi
if ! grep -q 'bullseye-updater' "$STUB/events"; then pass "no self-update after a rollback"; else fail "self-update after rollback" "$(grep bullseye-updater "$STUB/events")"; fi
if ! grep -q 'image rm' "$STUB/events"; then pass "no image is removed after a rollback"; else fail "image removed after rollback" "$(grep 'image rm' "$STUB/events")"; fi

box wal-in-backup
printf OLDLOG >"$STUB/data/control.sqlite-wal"; touch "$STUB/verify_fails_0.2.0"; run
if [ "$(state)" = rolled-back ] && [ "$(cat "$STUB/data/control.sqlite-wal" 2>/dev/null)" = OLDLOG ]; then
  pass "a log that was in the backup is restored, not removed"
else fail "wal in backup" "$(show)"; fi

# test_index_moved_aside_only_when_index_schema_changed
box index-same
touch "$STUB/verify_fails_0.2.0"; run
if [ "$(state)" = rolled-back ] && ! grep -q '^run ' "$STUB/events"; then pass "the same index schema: the index stays"
else fail "index same" "$(show)"; fi
box index-changed
release_json 0.2.0 2; touch "$STUB/verify_fails_0.2.0"; run
runline="$(grep '^run ' "$STUB/events" || true)"
if [ "$(state)" = rolled-back ] && grep -q 'index.sqlite' <<<"$runline" && grep -q -- '--rm' <<<"$runline" && grep -q 'version=0.1.0' <<<"$runline" \
  && [ "$(line_no '^run ')" -lt "$(grep -n 'version=0.1.0 data=OLD' "$STUB/events" | tail -n 1 | cut -d: -f1)" ] \
  && ! grep -qE '(^|[;&|[:space:]])rm ' <<<"$runline" && grep -qF 'mv -n --' <<<"$runline"; then
  pass "a changed index schema: the index is moved aside, as the earlier release's user, before it starts"
else fail "index changed" "$(show)"; fi

# test_rollback_gate_failure_ends_failed_and_touches_nothing_more
box rollback-fails
touch "$STUB/verify_fails_0.2.0" "$STUB/verify_fails_0.1.0"; run
after_last="$(awk -v n="$(grep -n '^verify 0.1.0' "$STUB/events" | tail -n 1 | cut -d: -f1)" 'NR > n' "$STUB/events" | grep -vE '^verify ' || true)"
if [ "$(state)" = failed ] && [ "$(env_version)" = 0.1.0 ] && [ -z "$after_last" ] && [ -f "$(backup_dir "$id1")/manifest.json" ]; then
  pass "the earlier release failing its gate too ends failed, with the backup kept"
else fail "rollback gate fails" "$(show)"; fi
: >"$STUB/events"; run
if [ -z "$(events)" ] && [ "$(state)" = failed ]; then pass "after failed, the next pass touches nothing"; else fail "touches nothing more" "$(show)"; fi

# --- Resume after a crash ----------------------------------------------------------------------------------------------------
# test_resume_after_crash_in_switch_step: the updater is killed while the new release starts; on its restart the gate decides.
box crash
touch "$STUB/crash_at_up" "$STUB/verify_fails_0.2.0"
env PATH="$work/bin:$PATH" BULLSEYE_INSTALL_DIR="$STUB/install" BULLSEYE_DATA_DIR="$STUB/data" BULLSEYE_UPDATES_DIR="$STUB/updates" \
  BULLSEYE_UPDATE_WAIT=300 BULLSEYE_UPDATER_VERSION=0.1.0 BULLSEYE_IMAGE_REPO="$image_repo" COMPOSE_PROJECT_NAME=bullseye \
  bash "$script" --once >"$STUB/out" 2>&1 &
pid=$!
disown "$pid"
for _ in $(seq 1 300); do [ -f "$STUB/blocked" ] && break; "$real_sleep" 0.1; done
kill -9 "$pid" 2>/dev/null; [ -f "$STUB/blocked" ] && kill -9 "$(cat "$STUB/blocked")" 2>/dev/null
for _ in $(seq 1 50); do kill -0 "$pid" 2>/dev/null || break; "$real_sleep" 0.1; done
crashed_state="$(state)"
rm -f "$STUB/crash_at_up"
printf NEW >"$STUB/data/control.sqlite"; printf NEWLOG >"$STUB/data/control.sqlite-wal"
run
if [ "$crashed_state" = switching ] && [ "$(state)" = rolled-back ] && [ "$(env_version)" = 0.1.0 ] \
  && [ "$(cat "$STUB/data/control.sqlite")" = OLD ] && [ ! -e "$STUB/data/control.sqlite-wal" ]; then
  pass "killed mid-switch: on restart the gate fails and the rollback leaves .env at the version that passed"
else fail "resume after crash" "crashed in '$crashed_state'; $(show)"; fi
box crash-pass
touch "$STUB/crash_at_up"
env PATH="$work/bin:$PATH" BULLSEYE_INSTALL_DIR="$STUB/install" BULLSEYE_DATA_DIR="$STUB/data" BULLSEYE_UPDATES_DIR="$STUB/updates" \
  BULLSEYE_UPDATE_WAIT=300 BULLSEYE_UPDATER_VERSION=0.1.0 BULLSEYE_IMAGE_REPO="$image_repo" COMPOSE_PROJECT_NAME=bullseye \
  bash "$script" --once >"$STUB/out" 2>&1 &
pid=$!
disown "$pid"
for _ in $(seq 1 300); do [ -f "$STUB/blocked" ] && break; "$real_sleep" 0.1; done
kill -9 "$pid" 2>/dev/null; [ -f "$STUB/blocked" ] && kill -9 "$(cat "$STUB/blocked")" 2>/dev/null
for _ in $(seq 1 50); do kill -0 "$pid" 2>/dev/null || break; "$real_sleep" 0.1; done
rm -f "$STUB/crash_at_up"
run
if [ "$(state)" = "done" ] && [ "$(env_version)" = 0.2.0 ]; then pass "killed mid-switch: a new release that passes its gate on restart is done"
else fail "resume to done" "$(show)"; fi
# test_interrupted_before_switch_can_be_retried: killed before the switch (here in the stop), nothing changed: on restart the
# state is interrupted, never rolled-back (that is only a switch undone), and the same version may be asked for again.
box interrupted
touch "$STUB/crash_at_stop"
env PATH="$work/bin:$PATH" BULLSEYE_INSTALL_DIR="$STUB/install" BULLSEYE_DATA_DIR="$STUB/data" BULLSEYE_UPDATES_DIR="$STUB/updates" \
  BULLSEYE_UPDATE_WAIT=300 BULLSEYE_UPDATER_VERSION=0.1.0 BULLSEYE_IMAGE_REPO="$image_repo" COMPOSE_PROJECT_NAME=bullseye \
  bash "$script" --once >"$STUB/out" 2>&1 &
pid=$!
disown "$pid"
for _ in $(seq 1 300); do [ -f "$STUB/blocked" ] && break; "$real_sleep" 0.1; done
kill -9 "$pid" 2>/dev/null; [ -f "$STUB/blocked" ] && kill -9 "$(cat "$STUB/blocked")" 2>/dev/null
for _ in $(seq 1 50); do kill -0 "$pid" 2>/dev/null || break; "$real_sleep" 0.1; done
rm -f "$STUB/crash_at_stop" "$STUB/blocked"
run
if [ "$(state)" = interrupted ] && [ "$(env_version)" = 0.1.0 ] && grep -q 'version=0.1.0' <<<"$(grep '^up ' "$STUB/events" | tail -n 1)" \
  && ! grep -q '^verify 0.2.0' "$STUB/events"; then
  pass "killed before the switch: interrupted, not rolled-back; 0.1.0 runs again"
else fail "interrupted state" "$(show)"; fi
request "$id2" 0.2.0
run
if [ "$(state)" = "done" ] && [ "$(env_version)" = 0.2.0 ] && grep -q "\"id\":\"$id2\"" "$STUB/updates/status.json"; then
  pass "an interrupted version is asked for again and installed, never skipped as bad"
else fail "retry after interrupted" "$(show)"; fi

# test_crash_between_journal_and_switch: killed after the journal says switching but before .env names the new release.
box crash-before-env
release_json 0.2.0 2
touch "$STUB/crash_at_env"
env PATH="$work/bin:$PATH" BULLSEYE_INSTALL_DIR="$STUB/install" BULLSEYE_DATA_DIR="$STUB/data" BULLSEYE_UPDATES_DIR="$STUB/updates" \
  BULLSEYE_UPDATE_WAIT=300 BULLSEYE_UPDATER_VERSION=0.1.0 BULLSEYE_IMAGE_REPO="$image_repo" COMPOSE_PROJECT_NAME=bullseye \
  bash "$script" --once >"$STUB/out" 2>&1 &
pid=$!
disown "$pid"
for _ in $(seq 1 300); do [ -f "$STUB/blocked" ] && break; "$real_sleep" 0.1; done
kill -9 "$pid" 2>/dev/null; [ -f "$STUB/blocked" ] && kill -9 "$(cat "$STUB/blocked")" 2>/dev/null
for _ in $(seq 1 50); do kill -0 "$pid" 2>/dev/null || break; "$real_sleep" 0.1; done
crashed_state="$(state)" crashed_env="$(env_version)"
rm -f "$STUB/crash_at_env" "$STUB/blocked"
: >"$STUB/log"
run
if [ "$crashed_state" = switching ] && [ "$crashed_env" = 0.1.0 ] && [ "$(state)" = interrupted ] && [ "$(env_version)" = 0.1.0 ] \
  && ! grep -q '^run ' "$STUB/events" && ! grep -q "^chown 1654:1654 $STUB/data/" "$STUB/log" && [ "$(cat "$STUB/data/control.sqlite")" = OLD ]; then
  pass "killed between the switching journal and .env: interrupted, no restore and no index moved"
else fail "crash before .env" "crashed in '$crashed_state' with .env '$crashed_env'; $(show)"; fi

# Handled ids are kept whole: an id handled long ago is still ignored.
box old-id
{ echo "$id1"; for i in $(seq 1 1500); do printf '01JD3M5X0A7Q8R9S0T%08d\n' "$i"; done; } >"$STUB/updates/handled"
# One more request handled since (refused: that version runs), then the old id again.
request "$id2" 0.1.0; run
: >"$STUB/events"; rm -f "$STUB/updates/status.json"
request "$id1" 0.2.0; run
if [ -z "$(events)" ] && [ ! -f "$STUB/updates/status.json" ] && [ "$(env_version)" = 0.1.0 ]; then pass "an id handled 1500 requests ago is still ignored"
else fail "old id" "$(show)"; fi

box forged-journal
printf '{"id":"%s","state":"rolling-back","from":"9.9.9","to":"0.2.0"}' "$id2" >"$STUB/updates/journal.json"
"$real_chmod" 666 "$STUB/updates/journal.json"
rm -f "$STUB/updates/request.json"; run
if [ "$(env_version)" = 0.1.0 ] && ! grep -qE '^(stop|up|run) ' "$STUB/events"; then pass "a journal not in the updater's own shape is not acted on"
else fail "forged journal" "$(show)"; fi

# --- History: how each update ended, kept by the updater ---------------------------------------------------------------------
# test_history_records_every_outcome_with_who_asked: every ended update is one line of updates/history, the updater's own file, so the
# app can tell an automatic attempt and a version that was rolled back, even after status.json moved on.
STUB="$happy"
if grep -qE "^\\{\"id\":\"$id1\",\"state\":\"done\",\"from\":\"0\\.1\\.0\",\"to\":\"0\\.2\\.0\",\"requestedBy\":\"0123456789abcdef0123456789abcdef\",\"at\":\"[0-9T:Z-]+\"\\}\$" "$STUB/updates/history" \
  && grep -q '"requestedBy":"0123456789abcdef0123456789abcdef"' "$STUB/updates/status.json"; then
  pass "history keeps the outcome, its versions and who asked; status.json says who asked"
else fail "history line" "$(cat "$STUB/updates/history" 2>/dev/null) | $(cat "$STUB/updates/status.json")"; fi
box history-rollback
sed -i 's/"requestedBy":"[^"]*"/"requestedBy":"schedule"/' "$STUB/updates/request.json"
touch "$STUB/verify_fails_0.2.0"; run
if [ "$(state)" = rolled-back ] && grep -qE "^\\{\"id\":\"$id1\",\"state\":\"rolled-back\",\"from\":\"0\\.1\\.0\",\"to\":\"0\\.2\\.0\",\"requestedBy\":\"schedule\"," "$STUB/updates/history"; then
  pass "a rollback asked for by the schedule is in the history as such"
else fail "history rollback" "$(cat "$STUB/updates/history" 2>/dev/null)"; fi
rolled="$STUB"
box history-bounded
for i in $(seq 1 130); do printf '{"id":"01JD3M5X0A7Q8R9S0T%08d","state":"refused","from":"0.1.0","to":"0.2.0","requestedBy":"schedule","at":"2026-11-26T03:00:00Z"}\n' "$i"; done >"$STUB/updates/history"
run
if [ "$(wc -l <"$STUB/updates/history")" -le 100 ] && tail -n 1 "$STUB/updates/history" | grep -q "\"id\":\"$id1\",\"state\":\"done\""; then
  pass "the history is bounded (100 lines), the newest kept"
else fail "history bounded" "$(wc -l <"$STUB/updates/history") lines; last: $(tail -n 1 "$STUB/updates/history")"; fi

# test_schedule_never_retries_rolled_back: the schedule asking again for a version this server rolled back is refused by the updater
# itself, before anything is fetched or stopped (the app does not ask; this is the second lock). An admin may still ask for it.
STUB="$rolled"
: >"$STUB/events"; : >"$STUB/log"; rm -f "$STUB/verify_fails_0.2.0"
printf '{"id":"%s","target":"0.2.0","requestedBy":"schedule","at":"2026-11-27T03:00:00Z"}\n' "$id2" >"$STUB/updates/request.json"
run
if [ "$(state)" = refused ] && no_stop && ! grep -q curl "$STUB/log" && grep -qi 'rolled back' "$STUB/updates/status.json" && [ "$(env_version)" = 0.1.0 ]; then
  pass "the schedule never asks again for a version that was rolled back: refused before anything"
else fail "schedule retry of rolled-back" "$(show)"; fi
request "01JD3M5X0A7Q8R9S0T1V2W3XB1" 0.2.0; run
if [ "$(state)" = "done" ] && [ "$(env_version)" = 0.2.0 ]; then pass "an admin may ask again for a version that was rolled back"
else fail "admin retry of rolled-back" "$(show)"; fi
box schedule-after-interrupted
printf '{"id":"%s","state":"interrupted","from":"0.1.0","to":"0.2.0","requestedBy":"schedule","at":"2026-11-25T03:00:00Z"}\n' "$id2" >"$STUB/updates/history"
sed -i 's/"requestedBy":"[^"]*"/"requestedBy":"schedule"/' "$STUB/updates/request.json"; run
if [ "$(state)" = "done" ]; then pass "the schedule may ask again for a version that was only interrupted"
else fail "schedule after interrupted" "$(show)"; fi

# --- Old backups: removed only by the updater's own ledger --------------------------------------------------------------------
# Every backup the updater makes is one line of updates/backups.ledger once its manifest is written: "<id> <from> <to> kept". After an
# update passes (and only then), the backups beyond the newest BULLSEYE_UPDATE_KEEP (3) are removed, by that ledger alone; never by a
# look at the folder's names. Never removed: the newest; one made from the running or the previous version; one of the update in hand
# or of one that ended interrupted or failed; anything the ledger does not name; anything that is not a plain folder of the updater's
# with the manifest the ledger says; anything outside /data/backups.
ida="01JD3M5X0A7Q8R9S0T1V2W3XA1" idb="01JD3M5X0A7Q8R9S0T1V2W3XA2" idc="01JD3M5X0A7Q8R9S0T1V2W3XA3" idd="01JD3M5X0A7Q8R9S0T1V2W3XA4"
ide="01JD3M5X0A7Q8R9S0T1V2W3XA5" idf="01JD3M5X0A7Q8R9S0T1V2W3XA6"
old_backup() { # old_backup <id> <from> <to> [ledger|no-ledger] [manifest|no-manifest]: a backup as backup() leaves it
  local d="$STUB/data/backups/update-$2-to-$3-$1"
  mkdir -p "$d/data"
  printf 'DB-%s' "$1" >"$d/data/control.sqlite"
  if [ "${5:-manifest}" = manifest ]; then
    printf '{\n  "from": "%s",\n  "to": "%s",\n  "id": "%s",\n  "made": "2026-11-01T03:00:00Z",\n  "files": [\n    {"path":"control.sqlite","size":5,"sha256":"%064d","owner":"1654:1654","mode":"600"}\n  ]\n}\n' "$2" "$3" "$1" 0 >"$d/manifest.json"
  fi
  if [ "${4:-ledger}" = ledger ]; then printf '%s %s %s kept\n' "$1" "$2" "$3" >>"$STUB/updates/backups.ledger"; fi
}
four_old() { # four backups older than this update's, none of the running or previous version
  old_backup "$ida" 0.0.1 0.0.2; old_backup "$idb" 0.0.2 0.0.3; old_backup "$idc" 0.0.3 0.0.4; old_backup "$idd" 0.0.4 0.0.5
}
bdir() { echo "$STUB/data/backups/update-$2-to-$3-$1"; }
leftovers() { find "$STUB/data/backups" -maxdepth 1 -name '.pruning-*' | tr '\n' ' '; }
kept_others() { # what is never a backup of the ledger's, all still there
  [ -f "$STUB/data/backups/kept-by-hand/note.txt" ] && [ -f "$STUB/data/control.sqlite.v30.bak" ] && [ -f "$STUB/data/keys/server.key" ] \
    && [ -f "$STUB/data/models/detector.onnx" ]
}

# test_prune_keeps_newest_three
box prune
four_old; run
if [ "$(state)" = "done" ] && [ ! -e "$(bdir "$ida" 0.0.1 0.0.2)" ] && [ ! -e "$(bdir "$idb" 0.0.2 0.0.3)" ] \
  && [ -f "$(bdir "$idc" 0.0.3 0.0.4)/manifest.json" ] && [ -f "$(bdir "$idd" 0.0.4 0.0.5)/manifest.json" ] \
  && [ -f "$(backup_dir "$id1")/manifest.json" ] && [ -z "$(leftovers)" ] && kept_others \
  && [ "$(cut -d' ' -f1 "$STUB/updates/backups.ledger" | tr '\n' ' ')" = "$idc $idd $id1 " ]; then
  pass "after a pass the newest three backups stay, older ones of the ledger go, and the ledger says so"
else fail "prune keeps newest three" "$(ls -A "$STUB/data/backups" | tr '\n' ' ') | $(tr '\n' ';' <"$STUB/updates/backups.ledger" 2>/dev/null) | $(show)"; fi
if grep -q "^$id1 0.1.0 0.2.0 kept\$" "$STUB/updates/backups.ledger"; then pass "the new backup joins the ledger"
else fail "ledger line of the new backup" "$(cat "$STUB/updates/backups.ledger" 2>/dev/null)"; fi
if grep '^rm ' "$STUB/log" | grep -qvE "^rm -r -- \\.pruning-($ida|$idb) in $(cd -P "$STUB/data/backups" && pwd -P)\$"; then
  fail "every removal is of a ledger backup, renamed aside, by its relative name inside backups" "$(grep '^rm ' "$STUB/log")"
else pass "every removal is of a ledger backup, renamed aside, by its relative name inside backups"; fi
# test_prune_idempotent
prune_listing="$(ls -A "$STUB/data/backups" | tr '\n' ' ')" prune_ledger="$(cat "$STUB/updates/backups.ledger")"
: >"$STUB/log"; run; run
if [ "$(ls -A "$STUB/data/backups" | tr '\n' ' ')" = "$prune_listing" ] && [ "$(cat "$STUB/updates/backups.ledger")" = "$prune_ledger" ] \
  && ! grep -q '^rm ' "$STUB/log"; then
  pass "passes after the removal remove nothing more"
else fail "prune idempotent" "$(ls -A "$STUB/data/backups" | tr '\n' ' ') | $(grep '^rm ' "$STUB/log")"; fi

box prune-keep-env
four_old; run BULLSEYE_UPDATE_KEEP=1
if [ "$(state)" = "done" ] && [ ! -e "$(bdir "$idd" 0.0.4 0.0.5)" ] && [ -f "$(backup_dir "$id1")/manifest.json" ]; then
  pass "BULLSEYE_UPDATE_KEEP=1 keeps the newest alone"
else fail "keep 1" "$(ls -A "$STUB/data/backups" | tr '\n' ' ')"; fi
box prune-keep-zero
four_old; run BULLSEYE_UPDATE_KEEP=0
if [ "$(state)" = "done" ] && [ -f "$(backup_dir "$id1")/manifest.json" ]; then pass "BULLSEYE_UPDATE_KEEP=0 still keeps the newest (at least 1)"
else fail "keep 0" "$(ls -A "$STUB/data/backups" | tr '\n' ' ')"; fi
box prune-keep-many
four_old; run BULLSEYE_UPDATE_KEEP=50
if [ "$(state)" = "done" ] && [ -f "$(bdir "$ida" 0.0.1 0.0.2)/manifest.json" ]; then pass "BULLSEYE_UPDATE_KEEP above 10 keeps 10"
else fail "keep many" "$(ls -A "$STUB/data/backups" | tr '\n' ' ')"; fi

# test_prune_never_touches_dirs_without_manifest; test_prune_never_touches_other_names_under_backups
box prune-strangers
four_old
old_backup "$ide" 0.0.0 0.0.1 ledger no-manifest
sed -i "1i $ide 0.0.0 0.0.1 kept" "$STUB/updates/backups.ledger"; sed -i '$d' "$STUB/updates/backups.ledger"
old_backup "$idf" 0.0.0 0.0.1 no-ledger
mkdir -p "$STUB/data/backups/.pruning-$idf" "$STUB/data/backups/update-junk"; printf X >"$STUB/data/backups/.pruning-$idf/x"
printf NOTE >"$STUB/data/backups/notes.txt"; printf X >"$STUB/data/backups/update-junk/x"
run
if [ "$(state)" = "done" ] && [ -d "$(bdir "$ide" 0.0.0 0.0.1)/data" ] && [ -f "$(bdir "$idf" 0.0.0 0.0.1)/manifest.json" ] \
  && [ -f "$STUB/data/backups/.pruning-$idf/x" ] && [ -f "$STUB/data/backups/notes.txt" ] && [ -f "$STUB/data/backups/update-junk/x" ] && kept_others \
  && [ ! -e "$(bdir "$ida" 0.0.1 0.0.2)" ] && [ ! -e "$(bdir "$idb" 0.0.2 0.0.3)" ]; then
  pass "a ledger backup without its manifest, a backup the ledger does not name, and other names in backups all stay"
else fail "prune strangers" "$(ls -A "$STUB/data/backups" | tr '\n' ' ')"; fi
box prune-wrong-manifest
four_old
sed -i "s/\"to\": \"0.0.2\"/\"to\": \"0.0.9\"/" "$(bdir "$ida" 0.0.1 0.0.2)/manifest.json"
run
if [ "$(state)" = "done" ] && [ -f "$(bdir "$ida" 0.0.1 0.0.2)/manifest.json" ] && [ ! -e "$(bdir "$idb" 0.0.2 0.0.3)" ]; then
  pass "a backup whose manifest is not the one the ledger names stays"
else fail "wrong manifest" "$(ls -A "$STUB/data/backups" | tr '\n' ' ')"; fi

# Protected whatever their age: the running and the previous version's, those of an update interrupted or failed, the update in hand.
box prune-protected
old_backup "$ide" 0.1.0 0.1.5; old_backup "$idf" 0.2.0 0.3.0
four_old
printf '{"id":"%s","state":"interrupted","from":"0.0.1","to":"0.0.2","requestedBy":"schedule","at":"2026-11-01T03:00:00Z"}\n' "$ida" >"$STUB/updates/history"
printf '{"id":"%s","state":"failed","from":"0.0.2","to":"0.0.3","requestedBy":"schedule","at":"2026-11-02T03:00:00Z"}\n' "$idb" >>"$STUB/updates/history"
run BULLSEYE_UPDATE_KEEP=1
if [ "$(state)" = "done" ] && [ -f "$(bdir "$ide" 0.1.0 0.1.5)/manifest.json" ] && [ -f "$(bdir "$idf" 0.2.0 0.3.0)/manifest.json" ] \
  && [ -f "$(bdir "$ida" 0.0.1 0.0.2)/manifest.json" ] && [ -f "$(bdir "$idb" 0.0.2 0.0.3)/manifest.json" ] && [ ! -e "$(bdir "$idc" 0.0.3 0.0.4)" ] \
  && [ ! -e "$(bdir "$idd" 0.0.4 0.0.5)" ] && [ -f "$(backup_dir "$id1")/manifest.json" ]; then
  pass "backups of the running and previous versions, and of updates interrupted or failed, stay whatever their age"
else fail "prune protected" "$(ls -A "$STUB/data/backups" | tr '\n' ' ')"; fi

# test_prune_after_done_only_never_after_rollback
box prune-rollback
four_old; touch "$STUB/verify_fails_0.2.0"; run
if [ "$(state)" = rolled-back ] && [ -f "$(bdir "$ida" 0.0.1 0.0.2)/manifest.json" ] && [ -f "$(bdir "$idb" 0.0.2 0.0.3)/manifest.json" ] \
  && [ -f "$(backup_dir "$id1")/manifest.json" ] && ! grep -q '^rm ' "$STUB/log"; then
  pass "a rollback keeps every backup"
else fail "prune after rollback" "$(ls -A "$STUB/data/backups" | tr '\n' ' ')"; fi
box prune-refused
four_old; echo 8 >"$STUB/preflight_rc"; run
if [ "$(state)" = refused ] && [ -f "$(bdir "$ida" 0.0.1 0.0.2)/manifest.json" ] && ! grep -q '^rm ' "$STUB/log"; then
  pass "a refusal removes no backup"
else fail "prune after refusal" "$(ls -A "$STUB/data/backups" | tr '\n' ' ')"; fi

# Nothing outside /data/backups: a ledger backup that is a link, a ledger line with a path in it, a ledger the app wrote.
box prune-outside
mkdir -p "$STUB/outside/data"; printf PRECIOUS >"$STUB/outside/data/control.sqlite"
four_old
rm -rf "$(bdir "$ida" 0.0.1 0.0.2)"
cp -r "$(bdir "$idb" 0.0.2 0.0.3)/manifest.json" "$STUB/outside/manifest.json"
sed -i "s/$idb/$ida/; s/\"from\": \"0.0.2\"/\"from\": \"0.0.1\"/; s/\"to\": \"0.0.3\"/\"to\": \"0.0.2\"/" "$STUB/outside/manifest.json"
# Where ln -s cannot make a link (Git Bash on Windows copies instead), the link half is left out and only the paths are checked.
linked=0
if ln -s "$STUB/outside" "$(bdir "$ida" 0.0.1 0.0.2)" 2>/dev/null && [ -L "$(bdir "$ida" 0.0.1 0.0.2)" ]; then linked=1
else rm -rf "$(bdir "$ida" 0.0.1 0.0.2)"; fi
sed -i "1i 01JD3M5X0A7Q8R9S0T1V2W3XC1 ../../../outside 0.0.1 kept" "$STUB/updates/backups.ledger"
sed -i "1i 01JD3M5X0A7Q8R9S0T1V2W3XC2 0.0.1/../../.. 0.0.1 kept" "$STUB/updates/backups.ledger"
run
if [ "$(state)" = "done" ] && [ "$(cat "$STUB/outside/data/control.sqlite" 2>/dev/null)" = PRECIOUS ] && [ -f "$STUB/outside/manifest.json" ] \
  && { [ "$linked" -eq 0 ] || [ -L "$(bdir "$ida" 0.0.1 0.0.2)" ]; } && kept_others && [ -f "$STUB/install/.env" ] \
  && [ ! -e "$(bdir "$idb" 0.0.2 0.0.3)" ] && [ -f "$(bdir "$idc" 0.0.3 0.0.4)/manifest.json" ] \
  && ! grep '^rm ' "$STUB/log" | grep -qv "^rm -r -- \\.pruning-$idb in "; then
  pass "a ledger line naming a path is ignored$([ "$linked" -eq 1 ] && echo ", and a ledger backup that is a link is not followed")"
else fail "prune outside" "$(find "$STUB/outside" | tr '\n' ' ') | $(ls -A "$STUB/data/backups" | tr '\n' ' ') | $(grep '^rm ' "$STUB/log")"; fi
box prune-foreign-ledger
four_old; touch "$STUB/foreign_backups.ledger"; run
if [ "$(state)" = "done" ] && [ -f "$(bdir "$ida" 0.0.1 0.0.2)/manifest.json" ] && ! grep -q '^rm ' "$STUB/log"; then
  pass "a ledger that is not the updater's own removes nothing"
else fail "foreign ledger" "$(ls -A "$STUB/data/backups" | tr '\n' ' ')"; fi
box prune-linked-backups
mkdir -p "$STUB/elsewhere"; four_old
mv "$STUB/data/backups"/* "$STUB/elsewhere/"; rmdir "$STUB/data/backups"
if ln -s "$STUB/elsewhere" "$STUB/data/backups" 2>/dev/null && [ -L "$STUB/data/backups" ]; then
  run
  if [ -f "$STUB/elsewhere/update-0.0.1-to-0.0.2-$ida/manifest.json" ] && ! grep -q '^rm ' "$STUB/log"; then
    pass "a backups folder that is a link is never removed from"
  else fail "linked backups folder" "$(ls -A "$STUB/elsewhere" | tr '\n' ' ') | $(show)"; fi
else pass "a backups folder that is a link is never removed from (no links here)"; fi

refused_lines() { # refused_lines <n>: n later refusals of the schedule in the history, as a nightly refusal would leave them
  local i
  for i in $(seq 1 "$1"); do
    printf '{"id":"01JD3M5X0A7Q8R9S0T%08d","state":"refused","from":"0.1.0","to":"0.9.0","requestedBy":"schedule","at":"2026-12-01T03:00:00Z"}\n' "$i"
  done >>"$STUB/updates/history"
}

# test_failed_backup_held_after_100_history_lines: a failed update's backup is held in the ledger itself, so no number of later
# history lines lets a pass remove it. The update to 0.2.0 fails (going back fails too), 120 refusals follow, then 0.2.0 and 0.3.0
# pass with BULLSEYE_UPDATE_KEEP=1: the failed backup stays, the ordinary one of 0.2.0 goes.
box held-failed
touch "$STUB/verify_fails_0.2.0" "$STUB/verify_fails_0.1.0"; run
failed_state="$(state)"
rm -f "$STUB/verify_fails_0.2.0" "$STUB/verify_fails_0.1.0"
refused_lines 120
request "$id2" 0.2.0; run BULLSEYE_UPDATE_KEEP=1
id3="01JD3M5X0A7Q8R9S0T1V2W3XB3"
echo 0.3.0 >"$STUB/to"; release_json 0.3.0 1; request "$id3" 0.3.0; run BULLSEYE_UPDATE_KEEP=1
if [ "$failed_state" = failed ] && [ "$(state)" = "done" ] && [ "$(env_version)" = 0.3.0 ] && [ -f "$(backup_dir "$id1")/manifest.json" ] \
  && [ ! -e "$(backup_dir "$id2")" ] && [ -f "$STUB/data/backups/update-0.2.0-to-0.3.0-$id3/manifest.json" ] \
  && grep -q "^$id1 0.1.0 0.2.0 held\$" "$STUB/updates/backups.ledger"; then
  pass "a failed update's backup is held in the ledger and outlives any number of history lines"
else fail "held after 100 lines" "failed as '$failed_state'; $(ls -A "$STUB/data/backups" | tr '\n' ' ') | $(tr '\n' ';' <"$STUB/updates/backups.ledger") | $(show)"; fi

# test_rolled_back_lock_outlives_100_history_lines: a version rolled back stays refused to the schedule after 120 later lines, and the
# app's reading of the history still finds it (the line is never evicted).
crash_once() { # crash_once <marker>: one pass killed where the marker blocks (or let finish when it never blocks)
  touch "$STUB/$1"
  env PATH="$work/bin:$PATH" BULLSEYE_INSTALL_DIR="$STUB/install" BULLSEYE_DATA_DIR="$STUB/data" BULLSEYE_UPDATES_DIR="$STUB/updates" \
    BULLSEYE_UPDATE_WAIT=300 BULLSEYE_UPDATER_VERSION=0.1.0 BULLSEYE_IMAGE_REPO="$image_repo" COMPOSE_PROJECT_NAME=bullseye \
    bash "$script" --once >"$STUB/out" 2>&1 &
  local pid=$!
  disown "$pid"
  for _ in $(seq 1 300); do { [ -f "$STUB/blocked" ] || ! kill -0 "$pid" 2>/dev/null; } && break; "$real_sleep" 0.1; done
  kill -9 "$pid" 2>/dev/null; [ -f "$STUB/blocked" ] && kill -9 "$(cat "$STUB/blocked")" 2>/dev/null
  for _ in $(seq 1 50); do kill -0 "$pid" 2>/dev/null || break; "$real_sleep" 0.1; done
  rm -f "$STUB/$1" "$STUB/blocked"
}
two_passes_keep_one() { # then 0.2.0 and 0.3.0 pass with BULLSEYE_UPDATE_KEEP=1 (the interrupted backup is then of neither version)
  request "$id2" 0.2.0; run BULLSEYE_UPDATE_KEEP=1
  echo 0.3.0 >"$STUB/to"; release_json 0.3.0 2; request "01JD3M5X0A7Q8R9S0T1V2W3XB3" 0.3.0; run BULLSEYE_UPDATE_KEEP=1
}

# test_interrupted_backup_held_alone: killed before .env names 0.2.0 (the backup made), the restart ends the update interrupted. 120
# refusals push its history line out; only "held" in the ledger keeps its backup through two passes with BULLSEYE_UPDATE_KEEP=1.
box held-interrupted
release_json 0.2.0 2
crash_once crash_at_env
run
interrupted_state="$(state)"
refused_lines 120
two_passes_keep_one
if [ "$interrupted_state" = interrupted ] && ! grep -q "\"id\":\"$id1\"" "$STUB/updates/history" && [ "$(env_version)" = 0.3.0 ] \
  && [ -f "$(backup_dir "$id1")/manifest.json" ] && grep -q "^$id1 0.1.0 0.2.0 held\$" "$STUB/updates/backups.ledger" \
  && [ ! -e "$(backup_dir "$id2")" ]; then
  pass "an interrupted update's backup is held by the ledger alone, its history line long gone"
else fail "held interrupted" "ended '$interrupted_state'; $(ls -A "$STUB/data/backups" | tr '\n' ' ') | $(tr '\n' ';' <"$STUB/updates/backups.ledger") | $(show)"; fi

# test_crash_between_journal_and_hold: killed after the journal says interrupted and before the backup is held; the next start holds
# the journal's backup, so 120 refusals and two passes with BULLSEYE_UPDATE_KEEP=1 still leave it.
box held-after-crash
release_json 0.2.0 2
crash_once crash_at_env
crash_once crash_at_hold
journal_state="$(sed -n 's/.*"state":"\([a-z-]*\)".*/\1/p' "$STUB/updates/journal.json")"
refused_lines 120
two_passes_keep_one
if [ "$journal_state" = interrupted ] && [ "$(env_version)" = 0.3.0 ] && [ -f "$(backup_dir "$id1")/manifest.json" ] \
  && grep -q "^$id1 0.1.0 0.2.0 held\$" "$STUB/updates/backups.ledger" && [ ! -e "$(backup_dir "$id2")" ]; then
  pass "killed between the journal and the hold, the backup is held at the next start and survives"
else fail "held after crash" "journal '$journal_state'; $(ls -A "$STUB/data/backups" | tr '\n' ' ') | $(tr '\n' ';' <"$STUB/updates/backups.ledger") | $(show)"; fi

box held-rolled-back
sed -i 's/"requestedBy":"[^"]*"/"requestedBy":"schedule"/' "$STUB/updates/request.json"
touch "$STUB/verify_fails_0.2.0"; run
rm -f "$STUB/verify_fails_0.2.0"
refused_lines 120
: >"$STUB/events"; : >"$STUB/log"
printf '{"id":"%s","target":"0.2.0","requestedBy":"schedule","at":"2026-12-02T03:00:00Z"}\n' "$id2" >"$STUB/updates/request.json"
run
if [ "$(state)" = refused ] && no_stop && grep -qi 'rolled back' "$STUB/updates/status.json" \
  && grep -q "\"id\":\"$id1\",\"state\":\"rolled-back\"" "$STUB/updates/history"; then
  pass "a version rolled back stays refused to the schedule after 120 later history lines"
else fail "rolled-back lock after 100 lines" "$(show) | $(grep -c '' "$STUB/updates/history") lines"; fi

# test_pruning_mark_rechecks_guards_at_start: a removal marked but not begun (the folder still under its own name) is finished at the
# next start only if the backup is still not guarded: one made from the running version goes back to kept instead.
box pruning-guarded
old_backup "$ida" 0.1.0 0.1.5; old_backup "$idb" 0.0.2 0.0.3
sed -i "s/^$ida 0.1.0 0.1.5 kept\$/$ida 0.1.0 0.1.5 pruning/; s/^$idb 0.0.2 0.0.3 kept\$/$idb 0.0.2 0.0.3 pruning/" "$STUB/updates/backups.ledger"
rm -f "$STUB/updates/request.json"; run
if [ -f "$(bdir "$ida" 0.1.0 0.1.5)/manifest.json" ] && grep -q "^$ida 0.1.0 0.1.5 kept\$" "$STUB/updates/backups.ledger" \
  && [ ! -e "$(bdir "$idb" 0.0.2 0.0.3)" ] && ! grep -q "^$idb " "$STUB/updates/backups.ledger"; then
  pass "a pruning mark is checked against the guards again before the removal is finished"
else fail "pruning mark rechecks guards" "$(ls -A "$STUB/data/backups" | tr '\n' ' ') | $(tr '\n' ';' <"$STUB/updates/backups.ledger")"; fi

# test_prune_never_during_an_update_in_hand: killed mid-update (in the stop), the restart finishes the update as interrupted and
# removes no backup, though the ledger has more than it keeps: only a pass removes any.
box prune-in-hand
four_old; touch "$STUB/crash_at_stop"
env PATH="$work/bin:$PATH" BULLSEYE_INSTALL_DIR="$STUB/install" BULLSEYE_DATA_DIR="$STUB/data" BULLSEYE_UPDATES_DIR="$STUB/updates" \
  BULLSEYE_UPDATE_WAIT=300 BULLSEYE_UPDATER_VERSION=0.1.0 BULLSEYE_IMAGE_REPO="$image_repo" COMPOSE_PROJECT_NAME=bullseye \
  bash "$script" --once >"$STUB/out" 2>&1 &
pid=$!
disown "$pid"
for _ in $(seq 1 300); do [ -f "$STUB/blocked" ] && break; "$real_sleep" 0.1; done
kill -9 "$pid" 2>/dev/null; [ -f "$STUB/blocked" ] && kill -9 "$(cat "$STUB/blocked")" 2>/dev/null
for _ in $(seq 1 50); do kill -0 "$pid" 2>/dev/null || break; "$real_sleep" 0.1; done
rm -f "$STUB/crash_at_stop" "$STUB/blocked"
run BULLSEYE_UPDATE_KEEP=1
if [ "$(state)" = interrupted ] && [ -f "$(bdir "$ida" 0.0.1 0.0.2)/manifest.json" ] && [ -f "$(bdir "$idd" 0.0.4 0.0.5)/manifest.json" ] \
  && ! grep -q '^rm ' "$STUB/log" && [ -z "$(leftovers)" ]; then
  pass "an update in hand, resumed after a crash, removes no backup"
else fail "prune during an update in hand" "$(ls -A "$STUB/data/backups" | tr '\n' ' ') | $(show)"; fi

# test_prune_consistent_after_crash: killed while removing an old backup; the next start finishes it from the ledger, and no other.
box prune-crash
four_old; touch "$STUB/crash_at_rm"
env PATH="$work/bin:$PATH" BULLSEYE_INSTALL_DIR="$STUB/install" BULLSEYE_DATA_DIR="$STUB/data" BULLSEYE_UPDATES_DIR="$STUB/updates" \
  BULLSEYE_UPDATE_WAIT=300 BULLSEYE_UPDATER_VERSION=0.1.0 BULLSEYE_IMAGE_REPO="$image_repo" COMPOSE_PROJECT_NAME=bullseye \
  bash "$script" --once >"$STUB/out" 2>&1 &
pid=$!
disown "$pid"
for _ in $(seq 1 300); do [ -f "$STUB/blocked" ] && break; "$real_sleep" 0.1; done
kill -9 "$pid" 2>/dev/null; [ -f "$STUB/blocked" ] && kill -9 "$(cat "$STUB/blocked")" 2>/dev/null
for _ in $(seq 1 50); do kill -0 "$pid" 2>/dev/null || break; "$real_sleep" 0.1; done
crashed_ledger="$(tr '\n' ';' <"$STUB/updates/backups.ledger")" crashed_left="$(leftovers)"
rm -f "$STUB/crash_at_rm" "$STUB/blocked"
run
if grep -q "$ida 0.0.1 0.0.2 pruning" <<<"$crashed_ledger" && [ -n "$crashed_left" ] && [ "$(state)" = "done" ] \
  && [ ! -e "$(bdir "$ida" 0.0.1 0.0.2)" ] && [ ! -e "$(bdir "$idb" 0.0.2 0.0.3)" ] && [ -z "$(leftovers)" ] \
  && [ -f "$(bdir "$idc" 0.0.3 0.0.4)/manifest.json" ] && ! grep -q pruning "$STUB/updates/backups.ledger" && kept_others; then
  pass "killed mid-removal: the ledger marks it, the next start finishes it and touches nothing else"
else fail "prune after crash" "ledger at crash '$crashed_ledger', left '$crashed_left'; now $(ls -A "$STUB/data/backups" | tr '\n' ' ') | $(tr '\n' ';' <"$STUB/updates/backups.ledger")"; fi

# --- What the script never does ----------------------------------------------------------------------------------------------
code="$(grep -v '^[[:space:]]*#' "$script")"
if grep -qE '\bprune\b|compose[^|;]* down\b|--volumes|volume rm|rm -rf|rm -fr|rm -R' <<<"$code"; then
  fail "the script never prunes, downs, removes volumes or forces a folder away" "$(grep -nE '\bprune\b| down\b|--volumes|volume rm|rm -rf|rm -fr|rm -R' <<<"$code")"
else pass "the script never prunes, downs, removes volumes or forces a folder away"; fi
# One place removes a folder: an old backup of the ledger's, already renamed aside to .pruning-<id>, by that relative name.
removals="$(grep -E '\brm (-[a-zA-Z]+ )*-r\b' <<<"$code")"
if [ "$(grep -c '' <<<"$removals")" -eq 1 ] && grep -qE 'rm -r -- "\.pruning-\$[a-z_]+"' <<<"$removals"; then
  pass "the one folder removal is a ledger backup renamed aside, by its relative name"
else fail "one folder removal" "$removals"; fi
if grep -qE 'docker (run|create)' <<<"$code" && [ "$(grep -cE 'docker (run|create)' <<<"$code")" -eq 1 ] \
  && grep -E 'docker (run|create)' <<<"$code" | grep -qF '"$updater_repo@$updater_digest"'; then
  pass "the only container it starts outside compose is its own new image, by digest"
else fail "docker run" "$(grep -nE 'docker (run|create)' <<<"$code")"; fi
# The steps a refusal points to are there: Updating, "Update by hand" (#update-by-hand).
if grep -qx '## Update by hand' "$repo/docs/src/content/docs/updating.md" && grep -qF 'updating.md#update-by-hand' "$script"; then
  pass "a refusal's steps by hand exist on the Updating page"
else fail "steps by hand" "no '## Update by hand' in updating.md, or the script does not point to it"; fi
# Both endings are documented: interrupted (nothing changed) and rolled-back (a switch undone).
if grep -q '`interrupted`' "$repo/docs/src/content/docs/updating.md" && grep -q '`rolled-back`' "$repo/docs/src/content/docs/updating.md"; then
  pass "interrupted and rolled-back are documented"
else fail "states documented" "updating.md lacks interrupted or rolled-back"; fi
# The signature rules are the install script's: the same first signed release and the same signer.
for name in FIRST_SIGNED_VERSION repo; do
  a="$(grep -m1 "^$name=" "$repo/deploy/install.sh")"; b="$(grep -m1 "^$name=" "$script")"
  if [ -n "$a" ] && [ "$a" = "$b" ]; then pass "$name is the install script's"; else fail "$name is the install script's" "'$a' vs '$b'"; fi
done
a="$(awk '/^signer=\(/,/\)$/' "$repo/deploy/install.sh")"; b="$(awk '/^signer=\(/,/\)$/' "$script")"
if [ -n "$a" ] && [ "$a" = "$b" ]; then pass "the signer is the install script's"; else fail "the signer is the install script's" "$b"; fi
# Nothing printed names a machine, an address or a user beyond the example ones.
if grep -oE '([0-9]{1,3}\.){3}[0-9]{1,3}' "$script" | grep -vqE '^192\.0\.2\.'; then fail "no addresses in the script" ""; else pass "no addresses in the script"; fi

[ "$(git -C "$repo" status --porcelain 2>/dev/null || true)" = "$status_before" ] || fail "the repository is unchanged" "$(git -C "$repo" status --porcelain)"
if [ "$failed" -eq 0 ]; then echo "updater.test.sh: all passed"; else echo "updater.test.sh: FAILED"; fi
exit "$failed"
