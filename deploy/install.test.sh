#!/usr/bin/env bash
# Tests of deploy/install.sh that need no machine, no network and no Docker: uname, id, ip, timedatectl, curl and docker are
# stubs on the PATH, and BULLSEYE_INSTALL_ROOT is a fake root for /etc/timezone, /sys/class/drm, /dev/dri and /dev/tty (a file of answers).
# curl serves a fake release from a folder; sha256sum is the real one, so the checksums are really checked. docker logs what
# it is asked and never starts anything. They cover: an existing install left alone (rerun exits cleanly), the checks before
# anything is written (checksums, the release's own version and compose contract), the .env written (pinned version, mode 600,
# no admin password, the time zone, the certificate address), the updater question, the GPU image chosen and its compose block
# turned on, the platform and user checks, the image's signature and digest, and that nothing printed names the machine or
# its user.
# Run: bash deploy/install.test.sh
set -uo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
repo="$(cd "$here/.." && pwd)"
script="$here/install.sh"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
failed=0
pass() { echo "PASS $1"; }
fail() { echo "FAIL $1: $2"; failed=1; }
status_before="$(git -C "$repo" status --porcelain 2>/dev/null || true)"
digest="sha256:$(printf '%064d' 0 | tr 0 a)"
updater_digest="sha256:$(printf '%064d' 0 | tr 0 c)"
openvino_digest="sha256:$(printf '%064d' 0 | tr 0 d)"
cuda_digest="sha256:$(printf '%064d' 0 | tr 0 e)"

mkdir -p "$work/bin" "$work/cosign-bin" "$work/nvidia-bin"
# uname: Linux, and the architecture in $STUB/arch (x86_64 unless set); $STUB/kernel replaces Linux.
cat >"$work/bin/uname" <<'EOF'
#!/usr/bin/env bash
case "${1:-}" in
  -s) cat "$STUB/kernel" 2>/dev/null || echo Linux ;;
  -m) cat "$STUB/arch" 2>/dev/null || echo x86_64 ;;
  *) echo Linux ;;
esac
EOF
# id: the user id in $STUB/uid, root unless set.
cat >"$work/bin/id" <<'EOF'
#!/usr/bin/env bash
[ "${1:-}" = -u ] && { cat "$STUB/uid" 2>/dev/null || echo 0; exit 0; }
echo "uid=0(root)"
EOF
# ip: the default route on eth0 and the address in $STUB/address (192.0.2.10 unless set).
cat >"$work/bin/ip" <<'EOF'
#!/usr/bin/env bash
case "$*" in
  *"route show default"*) echo "default via 192.0.2.1 dev eth0 proto static" ;;
  *"addr show dev eth0"*) echo "2: eth0    inet $(cat "$STUB/address" 2>/dev/null || echo 192.0.2.10)/24 brd 192.0.2.255 scope global eth0" ;;
  *) exit 1 ;;
esac
EOF
# timedatectl: never answers, so the time zone comes from the fake /etc/timezone.
printf '#!/usr/bin/env bash\nexit 1\n' >"$work/bin/timedatectl"
# curl: serves $STUB/release/<name> for .../releases/download/v<version>/<name>, and for -w '%{url_effective}' on
# .../releases/latest prints $STUB/latest_url. Logs each URL.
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
case "$url" in
  */releases/latest)
    [ -f "$STUB/latest_url" ] || exit 22
    [ -n "$out" ] && : >"$out"
    [ "$write" = '%{url_effective}' ] && cat "$STUB/latest_url"
    exit 0 ;;
  */releases/download/v*/*)
    # $STUB/neterr_<name>: the download fails before any answer, as a dropped connection does. A file not served is a 404:
    # printed when asked with -w '%{http_code}' (and no --fail), else exit 22 as --fail does.
    name="${url##*/}" version="${url%/*}"; version="${version##*/v}"
    [ ! -f "$STUB/neterr_$name" ] || { echo "curl: (56) Recv failure: Connection reset by peer" >&2; exit 56; }
    if [ "$version" != "$(cat "$STUB/served_version")" ] || [ ! -f "$STUB/release/$name" ]; then
      [ "$write" = '%{http_code}' ] && { echo 404; exit 0; }
      exit 22
    fi
    cp "$STUB/release/$name" "$out"
    [ "$write" != '%{http_code}' ] || echo 200 ;;
  *) exit 22 ;;
esac
EOF
# docker: logs each call to $STUB/log; never runs anything. info fails with $STUB/no_daemon; volume inspect finds
# bullseye_data with $STUB/volume; info --format .Runtimes lists nvidia with $STUB/nvidia_runtime, .OperatingSystem is Docker Desktop with $STUB/docker_desktop; ps lists $STUB/containers; image inspect answers $STUB/repo_digest (the release's digest
# unless set; for the updater image $STUB/updater_repo_digest, the release's updaterDigest unless set). compose up logs the BULLSEYE_IMAGE and COMPOSE_PROFILES it was given.
cat >"$work/bin/docker" <<'EOF'
#!/usr/bin/env bash
echo "docker $*" >>"$STUB/log"
case "$1" in
  info)
    [ ! -f "$STUB/no_daemon" ] || exit 1
    case "$*" in
      *Runtimes*) if [ -f "$STUB/nvidia_runtime" ]; then echo '{"nvidia":{"path":"nvidia-container-runtime"},"runc":{"path":"runc"}}'; else echo '{"runc":{"path":"runc"}}'; fi ;;
      *OperatingSystem*) if [ -f "$STUB/docker_desktop" ]; then echo "Docker Desktop"; else echo "Ubuntu 24.04 LTS"; fi ;;
    esac ;;
  volume) [ -f "$STUB/volume" ] ;;
  ps) cat "$STUB/containers" 2>/dev/null; exit 0 ;;
  image) case "$*" in *-updater*) cat "$STUB/updater_repo_digest" ;; *) cat "$STUB/repo_digest" ;; esac ;;
  compose)
    case "$*" in
      *"version --short"*) echo 2.29.1 ;;
      *" up "* | *" up") echo "up image=${BULLSEYE_IMAGE:-} version=${BULLSEYE_VERSION:-} profiles=${COMPOSE_PROFILES:-}" >>"$STUB/log" ;;
    esac ;;
esac
EOF
# cosign, only on the PATH when a case adds $work/cosign-bin: verify-blob fails with $STUB/blob_bad, verify (the image) with
# $STUB/image_bad.
cat >"$work/cosign-bin/cosign" <<'EOF'
#!/usr/bin/env bash
echo "cosign $*" >>"$STUB/log"
case "${1:-}" in
  verify-blob) [ ! -f "$STUB/blob_bad" ] || { echo "Error: none of the expected identities matched" >&2; exit 1; } ;;
  verify) [ ! -f "$STUB/image_bad" ] || { echo "Error: no matching signatures" >&2; exit 1; } ;;
esac
EOF
# nvidia-ctk, the NVIDIA Container Toolkit's tool, only on the PATH when a case adds $work/ctk-bin; never run by the script.
mkdir -p "$work/ctk-bin"
printf '#!/usr/bin/env bash\necho "nvidia-ctk $*" >>"$STUB/log"\n' >"$work/ctk-bin/nvidia-ctk"
chmod +x "$work/ctk-bin/nvidia-ctk"
# nvidia-smi, only on the PATH when a case adds $work/nvidia-bin.
printf '#!/usr/bin/env bash\necho "GPU 0: NVIDIA Example (UUID: GPU-00000000)"\n' >"$work/nvidia-bin/nvidia-smi"
chmod +x "$work"/bin/* "$work"/cosign-bin/* "$work"/nvidia-bin/*
# cosign is on the PATH by default, as the releases from 0.1.0 on are signed; $nocosign_path is a PATH without it.
base_path="$work/cosign-bin:$work/bin:/usr/bin:/bin"
nocosign_path="$work/bin:/usr/bin:/bin"

# A fresh case: an empty fake root with a time zone and a terminal, and release 0.1.0 served with its checksums.
box() {
  export STUB="$work/case-$1"
  root="$STUB/root" dir="$STUB/root/opt/bullseye"
  mkdir -p "$STUB/release" "$root/etc" "$root/dev"
  : >"$STUB/log"
  echo "Europe/Amsterdam" >"$root/etc/timezone"
  : >"$root/dev/tty"
  echo 0.1.0 >"$STUB/served_version"
  echo "ghcr.io/homosanians/bullseye@$digest" >"$STUB/repo_digest"
  echo "ghcr.io/homosanians/bullseye-updater@$updater_digest" >"$STUB/updater_repo_digest"
  UPDATER_JSON=null OPENVINO_JSON=null CUDA_JSON=null
  cp "$repo/deploy/docker-compose.yml" "$STUB/release/docker-compose.yml"
  sed "s/^BULLSEYE_VERSION=.*/BULLSEYE_VERSION=0.1.0/" "$repo/deploy/.env.example" >"$STUB/release/env.example"
  release_json 0.1.0 1
  sums
  rm -f "$STUB/release/SHA256SUMS.sigstore.json"
  signed_release
  PATH_EXTRA="" PATH_ONLY=""
}
release_json() {
  cat >"$STUB/release/release.json" <<EOF
{
  "version": "$1",
  "channel": "stable",
  "published": "2026-12-01T00:00:00Z",
  "image": "ghcr.io/homosanians/bullseye",
  "digest": "$digest",
  "updaterDigest": $UPDATER_JSON,
  "openvinoDigest": $OPENVINO_JSON,
  "cudaDigest": $CUDA_JSON,
  "minUpgradeFrom": "0.1.0",
  "compose": $2,
  "schemas": { "control": 31, "index": 1 },
  "contracts": { "api": "v1", "mediaControl": 1, "aiHost": 1 },
  "breaking": false,
  "notes": "https://github.com/Homosanians/bullseye/releases/tag/v$1"
}
EOF
}
sums() { (cd "$STUB/release" && sha256sum -- docker-compose.yml env.example release.json >SHA256SUMS); }
# A release signed once public: SHA256SUMS's cosign bundle published beside it (made after SHA256SUMS, so not listed in it).
signed_release() { echo '{"mediaType":"application/vnd.dev.sigstore.bundle.v0.3+json"}' >"$STUB/release/SHA256SUMS.sigstore.json"; }

# run <args>: install.sh with the stubs, in the fake root; output in $STUB/out, exit code in $rc.
run() {
  rc=0
  env PATH="${PATH_ONLY:-$PATH_EXTRA$base_path}" BULLSEYE_INSTALL_ROOT="$root" HOSTNAME=secretbox USER=tester \
    BULLSEYE_IMAGE=example.com/other BULLSEYE_VERSION=9.9.9 COMPOSE_PROFILES=other \
    bash "$script" --dir "$dir" "$@" >"$STUB/out" 2>&1 || rc=$?
  cat "$STUB/out" >>"$work/all-output"
}
started() { grep -q "^up " "$STUB/log"; }
nothing_written() { [ ! -e "$dir" ] && ! grep -q "^docker compose" <(grep -v "version --short" "$STUB/log"); }
env_value() { sed -n "s/^$1=//p" "$dir/.env"; }

# The happy path: --yes takes every default; the newest stable release is resolved and pinned.
box fresh
echo "https://github.com/Homosanians/bullseye/releases/tag/v0.1.0" >"$STUB/latest_url"
run --yes
if [ "$rc" -eq 0 ] && [ "$(env_value BULLSEYE_VERSION)" = 0.1.0 ] && [ -f "$dir/docker-compose.yml" ] \
  && cmp -s "$dir/docker-compose.yml" "$STUB/release/docker-compose.yml" && [ "$(env_value TZ)" = Europe/Amsterdam ]; then
  pass "env: the newest stable release pinned, its compose file, the time zone"
else fail "env" "rc=$rc $(cat "$STUB/out")"; fi
if grep -q "^up image= version= profiles=$" "$STUB/log" \
  && [ "$(grep -n "^docker pull ghcr.io/homosanians/bullseye:0.1.0$" "$STUB/log" | cut -d: -f1)" -lt "$(grep -n "^up " "$STUB/log" | cut -d: -f1)" ] \
  && grep -q -- "--project-directory $dir .* up --detach --pull never" "$STUB/log"; then
  pass "start: the release's image pulled, then started from the install folder with no pull, the shell's BULLSEYE_IMAGE, version and profiles not passed on"
else fail "start" "$(cat "$STUB/log")"; fi
# test_env_has_version_and_mode_600 (the mode only where the file system keeps modes; Windows does not).
probe="$work/mode-probe"; : >"$probe"; chmod 600 "$probe"
if [ "$(stat -c %a "$probe")" != 600 ]; then echo "SKIP env mode 600: this file system does not keep modes (CI checks it)"
elif [ "$(stat -c %a "$dir/.env")" = 600 ]; then pass "env: mode 600"
else fail "env mode" "$(stat -c %a "$dir/.env")"; fi
# test_no_admin_password_written
if grep -q "^BULLSEYE_ADMIN_PASSWORD=$" "$dir/.env" && ! grep -qE "^BULLSEYE_ADMIN_PASSWORD=.+" "$dir/.env" \
  && ! grep -q "^BULLSEYE_SETUP_CODE=" "$dir/.env" && grep -qi "setup code" "$STUB/out"; then
  pass "env: no admin password, so the setup code is asked; the output says how to read it"
else fail "admin password" "$(cat "$dir/.env")"; fi
# test_updater_no_leaves_profiles_unset
if ! grep -q "COMPOSE_PROFILES" "$dir/.env"; then pass "updater: by default, no profile"
else fail "updater default" "$(grep COMPOSE_PROFILES "$dir/.env")"; fi
if grep -q "^curl https://github.com/Homosanians/bullseye/releases/download/v0.1.0/SHA256SUMS$" "$STUB/log"; then
  pass "download: the release's own files, by its tag"
else fail "download URLs" "$(cat "$STUB/log")"; fi

# A rerun on an installed folder changes nothing and says how to update (test_refuses_existing_install_dir_with_env).
cp "$dir/.env" "$STUB/env.before"
: >"$STUB/log"
run --yes
if [ "$rc" -eq 0 ] && cmp -s "$dir/.env" "$STUB/env.before" && ! started && ! grep -q "^curl" "$STUB/log" \
  && grep -q "already installed" "$STUB/out" && grep -q "docker compose pull" "$STUB/out" && grep -q "0.1.0" "$STUB/out"; then
  pass "existing install: left alone, exits 0 with how to update"
else fail "existing install" "rc=$rc $(cat "$STUB/out") $(cat "$STUB/log")"; fi
if grep -qF "cd \"$dir\" && docker compose logs bullseye" "$work/all-output"; then pass "the setup-code command quotes the folder"
else fail "cd quoted" "$(grep "logs bullseye" "$work/all-output" | head -n 1)"; fi
# A .env this user cannot read (installed through sudo, rerun without): still "already installed", exit 0, no raw error.
chmod 000 "$dir/.env"
if [ -r "$dir/.env" ]; then echo "SKIP unreadable .env: this file system or user reads it anyway (CI checks it as a user)"
else
  run --yes
  if [ "$rc" -eq 0 ] && grep -q "already installed" "$STUB/out" && ! grep -qi "permission denied\|sed:" "$STUB/out"; then
    pass "an unreadable .env: already installed, exit 0, no raw error"
  else fail "unreadable env" "rc=$rc $(cat "$STUB/out")"; fi
fi
chmod 600 "$dir/.env"

# A folder that holds something else, without .env: refused, untouched.
box other-files
mkdir -p "$dir"; echo "mine" >"$dir/notes.txt"
run --yes --version 0.1.0
if [ "$rc" -eq 1 ] && [ "$(ls "$dir")" = notes.txt ] && ! started && grep -q "not empty" "$STUB/out"; then
  pass "a folder with other files: refused, untouched"
else fail "other files" "rc=$rc $(cat "$STUB/out")"; fi

# Bullseye's volumes already on the machine (another folder's install): refused, so a new folder never takes its data.
box volume
touch "$STUB/volume"
run --yes --version 0.1.0
if [ "$rc" -eq 1 ] && nothing_written && ! started && grep -q "bullseye_data" "$STUB/out"; then
  pass "existing bullseye_data volume: refused, nothing written"
else fail "existing volume" "rc=$rc $(cat "$STUB/out")"; fi
box container
echo "0123456789ab" >"$STUB/containers"
run --yes --version 0.1.0
if [ "$rc" -eq 1 ] && nothing_written && ! started; then pass "an existing bullseye container: refused"
else fail "existing container" "rc=$rc $(cat "$STUB/out")"; fi

# test_checksum_mismatch_stops_before_writing
box mismatch
echo "# changed on the way" >>"$STUB/release/docker-compose.yml"
run --yes --version 0.1.0
if [ "$rc" -eq 1 ] && nothing_written && ! started && grep -qi "checksum" "$STUB/out"; then
  pass "checksum mismatch: stops before writing"
else fail "checksum mismatch" "rc=$rc $(cat "$STUB/out")"; fi
# A file SHA256SUMS does not list is not taken on trust.
box unlisted
grep -v "env.example" "$STUB/release/SHA256SUMS" >"$STUB/sums" && mv "$STUB/sums" "$STUB/release/SHA256SUMS"
run --yes --version 0.1.0
if [ "$rc" -eq 1 ] && nothing_written && grep -q "env.example" "$STUB/out"; then pass "a file missing from SHA256SUMS: refused"
else fail "unlisted file" "rc=$rc $(cat "$STUB/out")"; fi
# The release's own files must name the version asked for and the compose contract this script knows.
box wrong-version
release_json 0.2.0 1; sums
run --yes --version 0.1.0
if [ "$rc" -eq 1 ] && nothing_written && grep -q "0.2.0" "$STUB/out"; then pass "release.json of another version: refused"
else fail "release.json version" "rc=$rc $(cat "$STUB/out")"; fi
box contract
release_json 0.1.0 2; sums
run --yes --version 0.1.0
if [ "$rc" -eq 1 ] && nothing_written && grep -qi "compose contract" "$STUB/out"; then pass "another compose contract: refused"
else fail "compose contract" "rc=$rc $(cat "$STUB/out")"; fi
box env-version
sed -i "s/^BULLSEYE_VERSION=.*/BULLSEYE_VERSION=latest/" "$STUB/release/env.example"; sums
run --yes --version 0.1.0
if [ "$rc" -eq 1 ] && nothing_written; then pass "env.example naming another version: refused"
else fail "env.example version" "rc=$rc $(cat "$STUB/out")"; fi

# Versions: latest is resolved to the exact release; staging needs a named prerelease; a malformed one is a usage error.
box staging-latest
run --yes --channel staging
if [ "$rc" -eq 2 ] && nothing_written && grep -q -- "--version" "$STUB/out"; then pass "staging without --version: asks for the version"
else fail "staging latest" "rc=$rc $(cat "$STUB/out")"; fi
box bad-version
run --yes --version "1.2;id"
if [ "$rc" -eq 2 ] && nothing_written && ! grep -q "^curl" "$STUB/log"; then pass "a malformed version: usage error, nothing fetched"
else fail "bad version" "rc=$rc $(cat "$STUB/out")"; fi
# Only a staging build published: the default install never takes it, and says how to name one.
box only-staging
run --yes
if [ "$rc" -eq 1 ] && nothing_written && grep -q "no stable release" "$STUB/out" && grep -q -- "--version X.Y.Z-staging.N" "$STUB/out" \
  && ! grep -q "/releases/download/" "$STUB/log"; then
  pass "only a staging build published: the default install says a staging build is named with --version"
else fail "only staging" "rc=$rc $(cat "$STUB/out")"; fi
box only-staging-page
echo "https://github.com/Homosanians/bullseye/releases" >"$STUB/latest_url"
run --yes
if [ "$rc" -eq 1 ] && nothing_written && grep -q "no stable release" "$STUB/out"; then
  pass "latest pointing at the releases page: no stable release"
else fail "only staging page" "rc=$rc $(cat "$STUB/out")"; fi
# A named staging build is installed without --channel, and --help says a staging build never gets latest.
box staging-named
echo 0.2.0-staging.1 >"$STUB/served_version"
release_json 0.2.0-staging.1 1
sed -i 's/"channel": "stable"/"channel": "staging"/' "$STUB/release/release.json"
sed -i "s/^BULLSEYE_VERSION=.*/BULLSEYE_VERSION=0.2.0-staging.1/" "$STUB/release/env.example"; sums
run --yes --version 0.2.0-staging.1
if [ "$rc" -eq 0 ] && [ "$(env_value BULLSEYE_VERSION)" = 0.2.0-staging.1 ]; then pass "a staging build named with --version: pinned"
else fail "staging named" "rc=$rc $(cat "$STUB/out")"; fi
run --help
if [ "$rc" -eq 0 ] && grep -q "never latest" "$STUB/out" && grep -q -- "--version X.Y.Z-staging.N" "$STUB/out"; then
  pass "--help: a staging build is never latest, it is named with --version"
else fail "help" "rc=$rc $(cat "$STUB/out")"; fi
# --help under curl | bash: the script has no file to read its header from, so the help is its own text.
rc=0; env PATH="$base_path" bash -s -- --help <"$script" >"$STUB/out" 2>&1 || rc=$?
if [ "$rc" -eq 0 ] && grep -q "never latest" "$STUB/out" && grep -q -- "--dir" "$STUB/out"; then pass "--help works piped (bash -s -- --help)"
else fail "help piped" "rc=$rc $(cat "$STUB/out")"; fi
# A stable version on the staging channel is refused: the channel follows the version.
box staging-stable
run --yes --channel staging --version 0.1.0
if [ "$rc" -eq 2 ] && nothing_written && grep -q "not a staging build" "$STUB/out"; then pass "--channel staging with a stable version: refused"
else fail "staging with stable version" "rc=$rc $(cat "$STUB/out")"; fi

# --dir: absolute, not /, no . or .. segments, after the trailing slash is stripped.
for bad in "//" "/" "/a/../b" "." "" "opt/bullseye" "/opt/./bullseye" "/opt/bullseye/.."; do
  box "dir-bad"
  rc=0
  env PATH="$base_path" BULLSEYE_INSTALL_ROOT="$root" bash "$script" --dir "$bad" --yes --version 0.1.0 >"$STUB/out" 2>&1 || rc=$?
  if [ "$rc" -eq 2 ] && ! grep -q "^curl" "$STUB/log" && grep -q -- "--dir" "$STUB/out"; then pass "--dir '$bad': refused"
  else fail "--dir '$bad'" "rc=$rc $(cat "$STUB/out")"; fi
done
box dir-trailing
run --yes --version 0.1.0 --dir "$dir/"
if [ "$rc" -eq 0 ] && [ -f "$dir/.env" ]; then pass "--dir with a trailing slash: the same folder"
else fail "--dir trailing" "rc=$rc $(cat "$STUB/out")"; fi

box latest-odd
echo "https://example.com/elsewhere" >"$STUB/latest_url"
run --yes
if [ "$rc" -eq 1 ] && nothing_written; then pass "latest redirect elsewhere: refused"
else fail "latest redirect" "rc=$rc $(cat "$STUB/out")"; fi
box prerelease
echo 0.2.0-rc.1 >"$STUB/served_version"
release_json 0.2.0-rc.1 1
sed -i 's/"channel": "stable"/"channel": "staging"/' "$STUB/release/release.json"
sed -i "s/^BULLSEYE_VERSION=.*/BULLSEYE_VERSION=0.2.0-rc.1/" "$STUB/release/env.example"; sums
run --yes --channel staging --version v0.2.0-rc.1
if [ "$rc" -eq 0 ] && [ "$(env_value BULLSEYE_VERSION)" = 0.2.0-rc.1 ]; then pass "a named prerelease on staging: pinned"
else fail "prerelease" "rc=$rc $(cat "$STUB/out")"; fi

# test_updater_yes_sets_compose_profiles: only when the release's compose file has the updater service.
box updater-yes
cat >>"$STUB/release/docker-compose.yml" <<'EOF'
  bullseye-updater:
    profiles: [updater]
    image: ghcr.io/homosanians/bullseye-updater:${BULLSEYE_VERSION}
EOF
cp "$STUB/release/docker-compose.yml" "$work/compose-with-updater.yml"
UPDATER_JSON="\"$updater_digest\""; release_json 0.1.0 1
sums
run --yes --version 0.1.0 --updater yes
if [ "$rc" -eq 0 ] && [ "$(env_value COMPOSE_PROFILES)" = updater ] && grep -qi "docker socket" "$STUB/out"; then
  pass "updater yes: COMPOSE_PROFILES=updater, the socket said"
else fail "updater yes" "rc=$rc $(cat "$STUB/out")"; fi
# The updater's image too is pulled before the start (compose starts with --pull never), checked to be the release's
# updaterDigest, and its signature verified.
if grep -qx "docker pull ghcr.io/homosanians/bullseye-updater:0.1.0" "$STUB/log" \
  && grep -qF "cosign verify --certificate-oidc-issuer https://token.actions.githubusercontent.com --certificate-identity-regexp ^https://github\\.com/Homosanians/bullseye/\\.github/workflows/publish\\.yml@refs/tags/v ghcr.io/homosanians/bullseye-updater@$updater_digest" "$STUB/log" \
  && [ "$(grep -n -m1 'bullseye-updater:0.1.0' "$STUB/log" | cut -d: -f1)" -lt "$(grep -n -m1 '^up ' "$STUB/log" | cut -d: -f1)" ]; then
  pass "updater yes: its image is pulled, signature and digest checked, before the start"
else fail "updater image" "$(cat "$STUB/log")"; fi
box updater-wrong-digest
cp "$work/compose-with-updater.yml" "$STUB/release/docker-compose.yml"
UPDATER_JSON="\"$updater_digest\""; release_json 0.1.0 1; sums
echo "ghcr.io/homosanians/bullseye-updater@sha256:$(printf '%064d' 0 | tr 0 e)" >"$STUB/updater_repo_digest"
run --yes --version 0.1.0 --updater yes
if [ "$rc" -eq 1 ] && nothing_written && grep -qi "updater" "$STUB/out"; then pass "an updater image of another digest: nothing written or started"
else fail "updater wrong digest" "rc=$rc $(cat "$STUB/out")"; fi
box updater-unsigned
cp "$work/compose-with-updater.yml" "$STUB/release/docker-compose.yml"
UPDATER_JSON="\"$updater_digest\""; release_json 0.1.0 1; sums
cat >"$work/cosign-bin/cosign" <<'EOF'
#!/usr/bin/env bash
echo "cosign $*" >>"$STUB/log"
case "$*" in *bullseye-updater@*) exit 1 ;; esac
exit 0
EOF
run --yes --version 0.1.0 --updater yes
if [ "$rc" -eq 1 ] && nothing_written && grep -qi "updater" "$STUB/out"; then pass "an updater image whose signature does not verify: nothing written or started"
else fail "updater unsigned" "rc=$rc $(cat "$STUB/out")"; fi
cat >"$work/cosign-bin/cosign" <<'EOF'
#!/usr/bin/env bash
echo "cosign $*" >>"$STUB/log"
case "${1:-}" in
  verify-blob) [ ! -f "$STUB/blob_bad" ] || { echo "Error: none of the expected identities matched" >&2; exit 1; } ;;
  verify) [ ! -f "$STUB/image_bad" ] || { echo "Error: no matching signatures" >&2; exit 1; } ;;
esac
EOF
box updater-no-image
cp "$work/compose-with-updater.yml" "$STUB/release/docker-compose.yml"; sums
run --yes --version 0.1.0 --updater yes
if [ "$rc" -eq 0 ] && ! grep -q "COMPOSE_PROFILES" "$dir/.env" && grep -qi "no updater" "$STUB/out" && ! grep -q "bullseye-updater" "$STUB/log"; then
  pass "a release with the service but no updater image (updaterDigest null): no profile, said so"
else fail "updater without image" "rc=$rc $(cat "$STUB/out")"; fi
box updater-absent
run --yes --version 0.1.0 --updater yes
if [ "$rc" -eq 0 ] && ! grep -q "COMPOSE_PROFILES" "$dir/.env" && grep -qi "no updater" "$STUB/out"; then
  pass "updater yes on a release without it: nothing written, said so"
else fail "updater absent" "rc=$rc $(cat "$STUB/out")"; fi
box updater-no
run --yes --version 0.1.0 --updater no
if [ "$rc" -eq 0 ] && ! grep -q "COMPOSE_PROFILES" "$dir/.env"; then pass "updater no: no profile"
else fail "updater no" "rc=$rc"; fi

# Questions are read from the terminal, never from standard input (curl | bash feeds the script there).
box asked
cat >>"$STUB/release/docker-compose.yml" <<'EOF'
  bullseye-updater:
    profiles: [updater]
EOF
UPDATER_JSON="\"$updater_digest\""; release_json 0.1.0 1
sums
printf '%s\n' "" "192.0.2.30" "y" >"$root/dev/tty"
run --version 0.1.0 </dev/null
if [ "$rc" -eq 0 ] && [ "$(env_value BULLSEYE_CERT_ADDRESSES)" = 192.0.2.30 ] && [ "$(env_value COMPOSE_PROFILES)" = updater ]; then
  pass "answers from the terminal: version confirmed, an address typed, the updater"
else fail "terminal answers" "rc=$rc $(cat "$STUB/out") $(cat "$dir/.env" 2>/dev/null)"; fi
box declined
printf '%s\n' "n" >"$root/dev/tty"
run --version 0.1.0
if [ "$rc" -eq 1 ] && nothing_written; then pass "the version declined: nothing written"
else fail "declined" "rc=$rc $(cat "$STUB/out")"; fi
box no-tty
rm "$root/dev/tty"
run --version 0.1.0
if [ "$rc" -eq 2 ] && nothing_written && grep -q -- "--yes" "$STUB/out"; then pass "no terminal and no --yes: says to use --yes"
else fail "no tty" "rc=$rc $(cat "$STUB/out")"; fi

# GPU: the release's image of the GPU's kind, by its own digest, with its compose block turned on in the installed copy.
intel_gpu() { # an Intel render node: its PCI vendor in sysfs and its /dev node
  mkdir -p "$root/sys/class/drm/renderD128/device" "$root/dev/dri"
  echo 0x8086 >"$root/sys/class/drm/renderD128/device/vendor"
  : >"$root/dev/dri/renderD128"
}
gpu_release() { # the release with both GPU images, served signed
  OPENVINO_JSON="\"$openvino_digest\"" CUDA_JSON="\"$cuda_digest\""
  release_json 0.1.0 1
  sums
}
uncommented() { grep -qx "$1" "$dir/docker-compose.yml"; }

# test_intel_gpu_installs_the_openvino_image_with_the_render_node_passed_in
box gpu-intel
intel_gpu; gpu_release
echo "ghcr.io/homosanians/bullseye@$openvino_digest" >"$STUB/repo_digest"
gid="$(stat -c %g "$root/dev/dri/renderD128")"
run --yes --version 0.1.0
if [ "$rc" -eq 0 ] && grep -q "^docker pull ghcr.io/homosanians/bullseye:0.1.0-openvino$" "$STUB/log" \
  && [ "$(env_value BULLSEYE_VARIANT)" = openvino ] && uncommented "    devices:" && uncommented "      - /dev/dri:/dev/dri" \
  && uncommented "    group_add:" && uncommented "      - \"$gid\"" && grep -q "^    # deploy:" "$dir/docker-compose.yml" \
  && grep -q "Intel GPU" "$STUB/out" && started; then
  pass "an Intel GPU installs the -openvino image by its digest, with /dev/dri and the render group turned on"
else fail "gpu intel" "rc=$rc $(cat "$STUB/out") $(grep -n 'dri\|group_add' "$dir/docker-compose.yml" 2>/dev/null)"; fi

# test_nvidia_gpu_with_the_toolkit_installs_the_cuda_image
box gpu-nvidia
gpu_release; : >"$STUB/nvidia_runtime"
echo "ghcr.io/homosanians/bullseye@$cuda_digest" >"$STUB/repo_digest"
PATH_EXTRA="$work/nvidia-bin:"
run --yes --version 0.1.0
if [ "$rc" -eq 0 ] && grep -q "^docker pull ghcr.io/homosanians/bullseye:0.1.0-cuda$" "$STUB/log" \
  && [ "$(env_value BULLSEYE_VARIANT)" = cuda ] && uncommented "    deploy:" && uncommented "            - driver: nvidia" \
  && grep -q "^    # devices:" "$dir/docker-compose.yml" && started; then
  pass "an NVIDIA GPU with the container toolkit installs the -cuda image with the GPU reserved"
else fail "gpu nvidia" "rc=$rc $(cat "$STUB/out")"; fi

# test_nvidia_gpu_without_the_toolkit_stays_on_the_cpu_and_says_why
box gpu-nvidia-no-toolkit
gpu_release
PATH_EXTRA="$work/nvidia-bin:"
run --yes --version 0.1.0
if [ "$rc" -eq 0 ] && grep -q "^docker pull ghcr.io/homosanians/bullseye:0.1.0$" "$STUB/log" && [ -z "$(env_value BULLSEYE_VARIANT)" ] \
  && grep -q "NVIDIA Container Toolkit" "$STUB/out" && cmp -s "$dir/docker-compose.yml" "$STUB/release/docker-compose.yml"; then
  pass "an NVIDIA GPU without the container toolkit stays on the CPU image and says why"
else fail "gpu nvidia no toolkit" "rc=$rc $(cat "$STUB/out")"; fi

# test_nvidia_toolkit_installed_but_not_configured_says_the_command
box gpu-nvidia-unconfigured
gpu_release
PATH_EXTRA="$work/nvidia-bin:$work/ctk-bin:"
run --yes --version 0.1.0
if [ "$rc" -eq 0 ] && [ -z "$(env_value BULLSEYE_VARIANT)" ] && grep -q "Docker does not use it yet" "$STUB/out" \
  && grep -qF "sudo nvidia-ctk runtime configure --runtime=docker && sudo systemctl restart docker" "$STUB/out" \
  && ! grep -q "^nvidia-ctk" "$STUB/log"; then
  pass "a toolkit installed but not configured installs the CPU image and prints the command that configures it"
else fail "gpu nvidia unconfigured" "rc=$rc $(cat "$STUB/out")"; fi
box gpu-nvidia-unconfigured-forced
gpu_release
PATH_EXTRA="$work/nvidia-bin:$work/ctk-bin:"
run --yes --version 0.1.0 --gpu nvidia
if [ "$rc" -ne 0 ] && nothing_written && grep -qF "nvidia-ctk runtime configure" "$STUB/out"; then
  pass "--gpu nvidia with the toolkit not configured stops before writing and prints the command"
else fail "gpu nvidia unconfigured forced" "rc=$rc $(cat "$STUB/out")"; fi

# test_nvidia_gpu_under_wsl_2_with_docker_desktop_installs_the_cuda_image
wsl_gpu() { mkdir -p "$root/usr/lib/wsl/lib"; : >"$root/dev/dxg"; : >"$root/usr/lib/wsl/lib/libcuda.so.1"; }
box gpu-wsl
gpu_release; wsl_gpu; : >"$STUB/docker_desktop"
echo "ghcr.io/homosanians/bullseye@$cuda_digest" >"$STUB/repo_digest"
run --yes --version 0.1.0
if [ "$rc" -eq 0 ] && grep -q "^docker pull ghcr.io/homosanians/bullseye:0.1.0-cuda$" "$STUB/log" \
  && [ "$(env_value BULLSEYE_VARIANT)" = cuda ] && uncommented "    deploy:" && started; then
  pass "an NVIDIA GPU under WSL 2 with Docker Desktop installs the -cuda image, with no nvidia-smi on the PATH"
else fail "gpu wsl" "rc=$rc $(cat "$STUB/out")"; fi

# test_wsl_2_without_the_nvidia_driver_or_docker_desktop_stays_on_the_cpu
box gpu-wsl-no-driver
gpu_release; wsl_gpu; rm "$root/usr/lib/wsl/lib/libcuda.so.1"; : >"$STUB/docker_desktop"
run --yes --version 0.1.0
first="$rc/$(env_value BULLSEYE_VARIANT)"
box gpu-wsl-docker-engine
gpu_release; wsl_gpu
run --yes --version 0.1.0
if [ "$first" = "0/" ] && [ "$rc" -eq 0 ] && [ -z "$(env_value BULLSEYE_VARIANT)" ] && grep -q "no NVIDIA runtime" "$STUB/out"; then
  pass "under WSL 2, dxg without the NVIDIA driver, or Docker Engine without the toolkit, stays on the CPU image"
else fail "gpu wsl cpu" "first=$first rc=$rc $(cat "$STUB/out")"; fi

# test_explicit_nvidia_without_the_toolkit_writes_nothing
box gpu-nvidia-forced
gpu_release
PATH_EXTRA="$work/nvidia-bin:"
run --yes --version 0.1.0 --gpu nvidia
if [ "$rc" -ne 0 ] && nothing_written && grep -q "NVIDIA Container Toolkit" "$STUB/out"; then
  pass "--gpu nvidia without the container toolkit stops before anything is written"
else fail "gpu nvidia forced" "rc=$rc $(cat "$STUB/out")"; fi

# test_release_without_the_gpu_image_stays_on_the_cpu
box gpu-old-release
intel_gpu
run --yes --version 0.1.0
if [ "$rc" -eq 0 ] && grep -q "^docker pull ghcr.io/homosanians/bullseye:0.1.0$" "$STUB/log" && [ -z "$(env_value BULLSEYE_VARIANT)" ] \
  && grep -q "has no -openvino image" "$STUB/out" && cmp -s "$dir/docker-compose.yml" "$STUB/release/docker-compose.yml"; then
  pass "a release without the GPU's image installs the CPU image and says so"
else fail "gpu old release" "rc=$rc $(cat "$STUB/out")"; fi

# test_gpu_none_keeps_the_cpu_image
box gpu-none
intel_gpu; gpu_release
run --yes --version 0.1.0 --gpu none
if [ "$rc" -eq 0 ] && grep -q "^docker pull ghcr.io/homosanians/bullseye:0.1.0$" "$STUB/log" && [ -z "$(env_value BULLSEYE_VARIANT)" ] \
  && cmp -s "$dir/docker-compose.yml" "$STUB/release/docker-compose.yml"; then
  pass "--gpu none installs the CPU image on a machine with a GPU"
else fail "gpu none" "rc=$rc $(cat "$STUB/out")"; fi

# test_declined_gpu_keeps_the_cpu_image
box gpu-declined
intel_gpu; gpu_release
printf 'n\ny\n\n\n' >"$root/dev/tty"  # the GPU question comes before the install's
run --version 0.1.0
if [ "$rc" -eq 0 ] && grep -q "^docker pull ghcr.io/homosanians/bullseye:0.1.0$" "$STUB/log" && [ -z "$(env_value BULLSEYE_VARIANT)" ]; then
  pass "answering no to the GPU question installs the CPU image"
else fail "gpu declined" "rc=$rc $(cat "$STUB/out")"; fi

# test_other_gpu_is_reported_and_left_alone
box gpu-other
gpu_release
mkdir -p "$root/sys/class/drm/renderD128/device" "$root/dev/dri"; echo 0x1002 >"$root/sys/class/drm/renderD128/device/vendor"
: >"$root/dev/dri/renderD128"
run --yes --version 0.1.0
if [ "$rc" -eq 0 ] && [ -z "$(env_value BULLSEYE_VARIANT)" ] && grep -q "neither Intel's nor NVIDIA's" "$STUB/out" \
  && cmp -s "$dir/docker-compose.yml" "$STUB/release/docker-compose.yml"; then
  pass "a GPU that is neither Intel's nor NVIDIA's is reported and the CPU image installed"
else fail "gpu other" "rc=$rc $(cat "$STUB/out")"; fi

# test_gpu_on_arm64_is_refused_when_asked_for
box gpu-arm
echo aarch64 >"$STUB/arch"
intel_gpu; gpu_release
run --yes --version 0.1.0 --gpu intel
if [ "$rc" -ne 0 ] && nothing_written && grep -q "amd64 only" "$STUB/out"; then
  pass "--gpu on arm64 stops before anything is written: the GPU images are amd64 only"
else fail "gpu arm" "rc=$rc $(cat "$STUB/out")"; fi

# test_unsupported_arch_exits_2
box arch
echo armv7l >"$STUB/arch"
run --yes --version 0.1.0
if [ "$rc" -eq 2 ] && nothing_written && ! grep -q "^curl" "$STUB/log"; then pass "unsupported architecture: exit 2"
else fail "arch" "rc=$rc $(cat "$STUB/out")"; fi
box arm64
echo aarch64 >"$STUB/arch"
run --yes --version 0.1.0
if [ "$rc" -eq 0 ]; then pass "arm64: installs"; else fail "arm64" "rc=$rc $(cat "$STUB/out")"; fi
box kernel
echo Darwin >"$STUB/kernel"
run --yes --version 0.1.0
if [ "$rc" -eq 2 ] && nothing_written; then pass "not Linux: exit 2"; else fail "kernel" "rc=$rc"; fi

# Users: root, or one who reaches the Docker daemon; anyone else is told what to do.
box user
echo 1000 >"$STUB/uid"; touch "$STUB/no_daemon"
run --yes --version 0.1.0
if [ "$rc" -eq 1 ] && nothing_written && grep -q "sudo" "$STUB/out" && grep -q "docker group" "$STUB/out"; then
  pass "a user without Docker access: refused, told to use sudo or the docker group"
else fail "user" "rc=$rc $(cat "$STUB/out")"; fi
box daemon
touch "$STUB/no_daemon"
run --yes --version 0.1.0
if [ "$rc" -eq 1 ] && nothing_written; then pass "no Docker daemon: refused"; else fail "daemon" "rc=$rc"; fi
box docker-user
echo 1000 >"$STUB/uid"
run --yes --version 0.1.0
if [ "$rc" -eq 0 ]; then pass "a user in the docker group: installs"; else fail "docker user" "rc=$rc $(cat "$STUB/out")"; fi

# The image: its digest must be the release's, and its signature is checked when cosign is there.
box digest
echo "ghcr.io/homosanians/bullseye@sha256:$(printf '%064d' 0 | tr 0 b)" >"$STUB/repo_digest"
run --yes --version 0.1.0
if [ "$rc" -eq 1 ] && ! started && nothing_written && grep -qi "digest" "$STUB/out"; then pass "pulled image of another digest: nothing written, not started"
else fail "digest" "rc=$rc $(cat "$STUB/out")"; fi
# Signatures. Every release from 0.1.0 on (the first public tag) is signed: its bundle must be there and verify, and a missing
# bundle, a failed download of it or a failed verification stops the install, with no way round suggested. Only a release
# before 0.1.0 (made while the repository was private) may lack it, and only when GitHub says it is not there (404).
# A prerelease without its bundle: prerelease <version>. Its base version decides, so 0.1.0-rc.1 must be signed, 0.0.9-rc.1 not.
unsigned_prerelease() {
  local v="${1:-0.0.9-rc.1}"
  rm -f "$STUB/release/SHA256SUMS.sigstore.json"
  echo "$v" >"$STUB/served_version"
  release_json "$v" 1
  sed -i 's/"channel": "stable"/"channel": "staging"/' "$STUB/release/release.json"
  sed -i "s/^BULLSEYE_VERSION=.*/BULLSEYE_VERSION=$v/" "$STUB/release/env.example"; sums
}
box signed-prerelease-stripped
unsigned_prerelease 0.1.0-rc.1
run --yes --version 0.1.0-rc.1
if [ "$rc" -eq 1 ] && nothing_written && grep -q "must be signed" "$STUB/out" && ! grep -q -- "--skip-signature-check" "$STUB/out"; then
  pass "0.1.0-rc.1 without its bundle: a prerelease of a signed version must be signed too"
else fail "stripped prerelease" "rc=$rc $(cat "$STUB/out")"; fi
box signed-staging-stripped
unsigned_prerelease 0.1.0-staging.2
run --yes --version 0.1.0-staging.2
if [ "$rc" -eq 1 ] && nothing_written && grep -q "must be signed" "$STUB/out"; then pass "0.1.0-staging.2 without its bundle: refused"
else fail "stripped staging" "rc=$rc $(cat "$STUB/out")"; fi
box unsigned-release
unsigned_prerelease
run --yes --version 0.0.9-rc.1
if [ "$rc" -eq 0 ] && grep -q "not signed" "$STUB/out" && grep -q "private" "$STUB/out" && ! grep -q "^cosign" "$STUB/log" \
  && ! grep -qi "signature verified" "$STUB/out"; then
  pass "a release before 0.1.0 without a bundle (404): said, installed on the checksums alone, cosign not run"
else fail "unsigned release" "rc=$rc $(cat "$STUB/out") $(cat "$STUB/log")"; fi
box unsigned-neterr
unsigned_prerelease; touch "$STUB/neterr_SHA256SUMS.sigstore.json"
run --yes --version 0.0.9-rc.1
if [ "$rc" -eq 1 ] && nothing_written && ! grep -q -- "--skip-signature-check" "$STUB/out"; then
  pass "a release before 0.1.0 whose bundle could not be fetched (not a 404): refused"
else fail "unsigned network error" "rc=$rc $(cat "$STUB/out")"; fi
box signed-missing
rm "$STUB/release/SHA256SUMS.sigstore.json"
run --yes --version 0.1.0
if [ "$rc" -eq 1 ] && nothing_written && ! started && grep -q "must be signed" "$STUB/out" \
  && ! grep -q -- "--skip-signature-check" "$STUB/out" && ! grep -q "releases/download/v0.1.0/docker-compose.yml$" "$STUB/log"; then
  pass "0.1.0 without its bundle: refused, no way round suggested"
else fail "signed missing" "rc=$rc $(cat "$STUB/out")"; fi
box signed-neterr
touch "$STUB/neterr_SHA256SUMS.sigstore.json"
run --yes --version 0.1.0
if [ "$rc" -eq 1 ] && nothing_written && ! started && ! grep -q -- "--skip-signature-check" "$STUB/out"; then
  pass "0.1.0 whose bundle could not be fetched: refused"
else fail "signed network error" "rc=$rc $(cat "$STUB/out")"; fi
box signed-tampered
echo '{"tampered":true}' >"$STUB/release/SHA256SUMS.sigstore.json"; touch "$STUB/blob_bad"
run --yes --version 0.1.0
if [ "$rc" -eq 1 ] && nothing_written && ! started && grep -q "did not verify" "$STUB/out" \
  && ! grep -q -- "--skip-signature-check" "$STUB/out"; then
  pass "a tampered bundle: refused"
else fail "signed tampered" "rc=$rc $(cat "$STUB/out")"; fi
box signed-later
echo 1.2.0 >"$STUB/served_version"
release_json 1.2.0 1
sed -i "s/^BULLSEYE_VERSION=.*/BULLSEYE_VERSION=1.2.0/" "$STUB/release/env.example"; sums
rm "$STUB/release/SHA256SUMS.sigstore.json"
run --yes --version 1.2.0
if [ "$rc" -eq 1 ] && nothing_written && grep -q "must be signed" "$STUB/out"; then pass "a release after 0.1.0 without its bundle: refused"
else fail "signed later" "rc=$rc $(cat "$STUB/out")"; fi
box signed
signed_release
PATH_EXTRA="$work/cosign-bin:"
run --yes --version 0.1.0
blob_line="$(grep -n "^cosign verify-blob " "$STUB/log" | cut -d: -f1)"
compose_line="$(grep -n "releases/download/v0.1.0/docker-compose.yml$" "$STUB/log" | cut -d: -f1)"
if [ "$rc" -eq 0 ] && [ -n "$blob_line" ] && [ "$blob_line" -lt "$compose_line" ] \
  && grep -q "^cosign verify-blob .*--bundle .*SHA256SUMS.sigstore.json .*certificate-identity-regexp .*SHA256SUMS$" "$STUB/log" \
  && grep -q "^cosign verify .*certificate-identity-regexp .*ghcr.io/homosanians/bullseye@$digest$" "$STUB/log" \
  && grep -qi "SHA256SUMS is signed" "$STUB/out" && grep -qi "image's signature verified" "$STUB/out"; then
  pass "a signed release: SHA256SUMS verified before any file is read, then the image's digest"
else fail "signed" "rc=$rc $(cat "$STUB/out") $(cat "$STUB/log")"; fi
box signed-bad-sums
signed_release; touch "$STUB/blob_bad"
PATH_EXTRA="$work/cosign-bin:"
run --yes --version 0.1.0
if [ "$rc" -eq 1 ] && nothing_written && ! started && ! grep -q -- "--skip-signature-check" "$STUB/out" \
  && ! grep -q "releases/download/v0.1.0/docker-compose.yml$" "$STUB/log"; then
  pass "SHA256SUMS's signature fails: stops before any other file, no way round suggested"
else fail "bad sums signature" "rc=$rc $(cat "$STUB/out")"; fi
box signed-bad-image
signed_release; touch "$STUB/image_bad"
PATH_EXTRA="$work/cosign-bin:"
run --yes --version 0.1.0
if [ "$rc" -eq 1 ] && nothing_written && ! started && ! grep -q -- "--skip-signature-check" "$STUB/out"; then
  pass "the image's signature fails: nothing written, no way round suggested"
else fail "bad image signature" "rc=$rc $(cat "$STUB/out")"; fi
box signed-no-cosign
signed_release
PATH_ONLY="$nocosign_path"
run --yes --version 0.1.0
if [ "$rc" -eq 1 ] && nothing_written && grep -q "install cosign" "$STUB/out"; then
  pass "a signed release without cosign: stops, says to install cosign"
else fail "signed without cosign" "rc=$rc $(cat "$STUB/out")"; fi
# --skip-signature-check: installs, with a loud warning of several lines on standard error that tamper protection is off.
rc=0
env PATH="$nocosign_path" BULLSEYE_INSTALL_ROOT="$root" bash "$script" --dir "$dir" --yes --version 0.1.0 --skip-signature-check \
  >"$STUB/stdout" 2>"$STUB/stderr" || rc=$?
cat "$STUB/stdout" "$STUB/stderr" >>"$work/all-output"
if [ "$rc" -eq 0 ] && grep -q "TAMPER PROTECTION IS OFF" "$STUB/stderr" && grep -qi "not verified" "$STUB/stderr" \
  && grep -qi "image" "$STUB/stderr" && [ "$(grep -c '' "$STUB/stderr")" -ge 3 ] && ! grep -q "TAMPER PROTECTION" "$STUB/stdout"; then
  pass "--skip-signature-check: installs, with a loud warning on standard error that nothing is verified"
else fail "skip signature" "rc=$rc out=$(cat "$STUB/stdout") err=$(cat "$STUB/stderr")"; fi

# test_never_prints_real_addresses: the address found is offered only when private; 192.0.2.10 (documentation) is not.
# Address detection: the private address of the default route (the test range, 172.16.250.0/24) is written with --yes,
# and offered as the default when asked.
box address-private
echo 172.16.250.10 >"$STUB/address"
run --yes --version 0.1.0
if [ "$rc" -eq 0 ] && [ "$(env_value BULLSEYE_CERT_ADDRESSES)" = 172.16.250.10 ] && grep -q "https://172.16.250.10/" "$STUB/out"; then
  pass "a private address on the default route: written, and the address to open"
else fail "address private" "rc=$rc $(cat "$STUB/out")"; fi
box address-offered
echo 172.16.250.10 >"$STUB/address"
printf '%s\n' "" "" >"$root/dev/tty"
run --version 0.1.0
if [ "$rc" -eq 0 ] && [ "$(env_value BULLSEYE_CERT_ADDRESSES)" = 172.16.250.10 ] && grep -q "\[172.16.250.10\]" "$STUB/out"; then
  pass "a private address offered as the default, Enter takes it"
else fail "address offered" "rc=$rc $(cat "$STUB/out")"; fi
box address-replaced
echo 172.16.250.10 >"$STUB/address"
printf '%s\n' "" "172.16.250.20" >"$root/dev/tty"
run --version 0.1.0
if [ "$rc" -eq 0 ] && [ "$(env_value BULLSEYE_CERT_ADDRESSES)" = 172.16.250.20 ] && ! grep -q "not a private address" "$STUB/out"; then
  pass "another private address typed: written"
else fail "address replaced" "rc=$rc $(cat "$STUB/out")"; fi
box address-given-private
echo 172.16.250.10 >"$STUB/address"
run --yes --version 0.1.0 --address 172.16.250.30
if [ "$rc" -eq 0 ] && [ "$(env_value BULLSEYE_CERT_ADDRESSES)" = 172.16.250.30 ] && ! grep -q "not a private address" "$STUB/out"; then
  pass "--address over the one found"
else fail "address given private" "rc=$rc $(cat "$STUB/out")"; fi

box address
run --yes --version 0.1.0
if [ "$rc" -eq 0 ] && [ -z "$(env_value BULLSEYE_CERT_ADDRESSES)" ] && grep -qi "no private" "$STUB/out"; then
  pass "a non-private address is not written"
else fail "address" "rc=$rc $(cat "$STUB/out")"; fi
box address-given
run --yes --version 0.1.0 --address 192.0.2.20
if [ "$rc" -eq 0 ] && [ "$(env_value BULLSEYE_CERT_ADDRESSES)" = 192.0.2.20 ]; then pass "--address: written"
else fail "address given" "rc=$rc $(cat "$STUB/out")"; fi
box address-bad
run --yes --version 0.1.0 --address "192.0.2.300"
if [ "$rc" -eq 2 ] && nothing_written; then pass "a malformed --address: usage error"; else fail "address bad" "rc=$rc"; fi

# A partial download runs nothing: every step is a function, called only from the last line.
box partial
half=$(( $(wc -c <"$script") / 2 ))
rc=0; head -c "$half" "$script" | env PATH="$base_path" BULLSEYE_INSTALL_ROOT="$root" bash >"$STUB/out" 2>&1 || rc=$?
if [ ! -s "$STUB/log" ] && nothing_written; then pass "a partial download runs nothing"
else fail "partial" "$(cat "$STUB/log")"; fi
# Cut inside the last line itself: "{ main" without its end is a syntax error, never a call of main without its arguments.
last="$(grep -n '^{ main "\$@"; }$' "$script" | cut -d: -f1)"
for cut in '{ main' '{ main "$@"' '{ main "$@";'; do
  : >"$STUB/log"
  { head -n "$((last - 1))" "$script"; printf '%s' "$cut"; } | env PATH="$base_path" BULLSEYE_INSTALL_ROOT="$root" bash >"$STUB/out" 2>&1
  if [ -n "$last" ] && [ ! -s "$STUB/log" ] && nothing_written; then pass "a download cut at '$cut' runs nothing"
  else fail "cut last line" "'$cut': $(cat "$STUB/log")"; fi
done

# Run through sudo, .env is root's alone: the commands printed carry sudo, and never the user's name.
box sudo
rc=0
env PATH="$base_path" BULLSEYE_INSTALL_ROOT="$root" SUDO_USER=tester bash "$script" --dir "$dir" --yes --version 0.1.0 >"$STUB/out" 2>&1 || rc=$?
cat "$STUB/out" >>"$work/all-output"
if [ "$rc" -eq 0 ] && grep -q 'sudo docker compose logs bullseye' "$STUB/out"; then pass "through sudo: the setup-code command carries sudo"
else fail "sudo" "rc=$rc $(cat "$STUB/out")"; fi
env PATH="$base_path" BULLSEYE_INSTALL_ROOT="$root" SUDO_USER=tester bash "$script" --dir "$dir" --yes >"$STUB/out" 2>&1
cat "$STUB/out" >>"$work/all-output"
if grep -q 'sudo docker compose pull && sudo docker compose up --detach' "$STUB/out"; then pass "through sudo: the update steps carry sudo"
else fail "sudo update steps" "$(cat "$STUB/out")"; fi

# The repository's compose file: any uncommented profiles line is one the script reads, so the updater is never missed silently.
updater_profile="$(bash -c "$(grep '^updater_profile=' "$script"); printf '%s' \"\$updater_profile\"")"
odd="$(grep -E '^[[:space:]]+profiles:' "$repo/deploy/docker-compose.yml" | grep -vE "$updater_profile" || true)"
if [ -n "$updater_profile" ] && [ -z "$odd" ]; then pass "the compose file's profiles lines are ones the script reads"
else fail "profiles pattern" "pattern='$updater_profile' unread: $odd"; fi
for line in '    profiles: [updater]' '    profiles: ["updater"]' "    profiles: [ 'updater' ]"; do
  if grep -qE "$updater_profile" <<<"$line"; then pass "updater profile read: $line"; else fail "updater profile" "$line"; fi
done
if ! grep -qE "$updater_profile" <<<'  #   profiles: [updater]'; then pass "a commented updater is not one"
else fail "commented updater" "matched"; fi

# Nothing printed, in any run, names the machine or its user.
if grep -q -e secretbox -e tester "$work/all-output"; then
  fail "secrets" "the output names the machine or the user: $(grep -e secretbox -e tester "$work/all-output" | head -n 3)"
else pass "no output names the machine or its user"; fi
# Private addresses only from the test range, 172.16.250.0/24; none in the script.
if grep -qE "\b(10|172|192\.168)\.[0-9]+\.[0-9]+" "$script" \
  || grep -oE "\b(10|172|192\.168)\.[0-9]+\.[0-9]+(\.[0-9]+)?" "$0" | grep -qvE '^172\.16\.250\.[0-9]+$'; then
  fail "addresses" "a private address outside 172.16.250.0/24 in the script or its test"
else pass "no real addresses in the script or its test"; fi

[ "$(git -C "$repo" status --porcelain 2>/dev/null || true)" = "$status_before" ] || fail "repository" "the tests changed the repository"
exit "$failed"
