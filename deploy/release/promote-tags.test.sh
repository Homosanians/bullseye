#!/usr/bin/env bash
# Tests of deploy/release/promote-tags.sh with no registry and no network: docker is a stub on the PATH that keeps a fake
# registry in a folder (each tag's digest, each digest's version label). They cover the moving tags of a release and of its GPU
# images (each to its own digest, never back to an older version), a GPU image not built, a digest missing from the registry
# (nothing moves), a run stopped half-way and run again, and a ref of another image.
# Run: bash deploy/release/promote-tags.test.sh
set -uo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
script="$here/promote-tags.sh"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
failed=0
pass() { echo "PASS $1"; }
fail() { echo "FAIL $1: $2"; failed=1; }

image=ghcr.io/example/bullseye
plain="sha256:$(printf '%064d' 0 | tr 0 a)"
openvino="sha256:$(printf '%064d' 0 | tr 0 b)"
cuda="sha256:$(printf '%064d' 0 | tr 0 c)"
old="sha256:$(printf '%064d' 0 | tr 0 d)"
newer="sha256:$(printf '%064d' 0 | tr 0 e)"

mkdir -p "$work/bin"
# docker buildx imagetools: inspect answers a tag's or a digest's manifest digest, or its version label for {{json .Image}};
# create points a tag at a digest the registry has, and fails for the tag in $REG/fail_on. Every call is logged.
cat >"$work/bin/docker" <<'EOF'
#!/usr/bin/env bash
echo "docker $*" >>"$REG/log"
key() { printf '%s' "$1" | tr '/:@' '___'; }
[ "$1 $2" = "buildx imagetools" ] || exit 9
case "$3" in
  inspect)
    ref="$4" format="$6"
    case "$ref" in
      *@sha256:*) digest="${ref#*@}" ;;
      *) [ -f "$REG/tag/$(key "$ref")" ] || exit 1; digest="$(cat "$REG/tag/$(key "$ref")")" ;;
    esac
    [ -f "$REG/digest/$(key "$digest")" ] || exit 1
    if [ "$format" = '{{json .Image}}' ]; then
      printf '{"config":{"Labels":{"org.opencontainers.image.version":"%s"}}}\n' "$(cat "$REG/digest/$(key "$digest")")"
    else echo "$digest"; fi ;;
  create)
    ref="$5" digest="${6#*@}"
    if [ -f "$REG/fail_on" ] && [ "$(cat "$REG/fail_on")" = "$ref" ]; then exit 1; fi
    [ -f "$REG/digest/$(key "$digest")" ] || exit 1
    echo "$digest" >"$REG/tag/$(key "$ref")" ;;
  *) exit 9 ;;
esac
EOF
chmod +x "$work/bin/docker"

key() { printf '%s' "$1" | tr '/:@' '___'; }
# A fresh registry: release 1.3.0's three images pushed under their own version tags, and older and newer releases.
box() {
  export REG="$work/$1"
  mkdir -p "$REG/tag" "$REG/digest"
  : >"$REG/log"
  for pair in "$plain 1.3.0" "$openvino 1.3.0" "$cuda 1.3.0" "$old 1.2.0" "$newer 1.4.0"; do
    echo "${pair#* }" >"$REG/digest/$(key "${pair% *}")"
  done
  tag 1.3.0 "$plain"; tag 1.3.0-openvino "$openvino"; tag 1.3.0-cuda "$cuda"
  OV="$openvino" CU="$cuda"
}
tag() { echo "$2" >"$REG/tag/$(key "$image:$1")"; }
names() { if [ -f "$REG/tag/$(key "$image:$1")" ]; then cat "$REG/tag/$(key "$image:$1")"; else echo none; fi; }
run() {
  rc=0
  env PATH="$work/bin:$PATH" IMAGE="$image" VERSION=1.3.0 DIGEST="$plain" OPENVINO_DIGEST="$OV" CUDA_DIGEST="$CU" \
    TAGS="$(printf '%s\n' "$image:1.3.0" "$image:1.3" "$image:latest")" bash "$script" >"$REG/out" 2>&1 || rc=$?
}
moved() { grep -c "imagetools create" "$REG/log"; }

# test_each_image_moves_its_own_tags_and_none_go_back
box release
tag latest "$old"; tag latest-cuda "$old"; tag latest-openvino "$newer"
run
if [ "$rc" -eq 0 ] && [ "$(names latest)" = "$plain" ] && [ "$(names 1.3)" = "$plain" ] && [ "$(names latest-cuda)" = "$cuda" ] \
  && [ "$(names 1.3-cuda)" = "$cuda" ] && [ "$(names 1.3-openvino)" = "$openvino" ] && [ "$(names 1.3.0-openvino)" = "$openvino" ]; then
  pass "each image's moving tags go to its own digest"
else fail "release" "rc=$rc $(cat "$REG/out")"; fi
if [ "$(names latest-openvino)" = "$newer" ] && grep -q "latest-openvino stays at 1.4.0" "$REG/out"; then
  pass "a GPU image's moving tag at a newer version stays there"
else fail "newer gpu tag" "latest-openvino names $(names latest-openvino): $(cat "$REG/out")"; fi

# test_a_gpu_image_not_built_moves_none_of_its_tags
box no-cuda
tag latest-cuda "$old"
CU=""
run
if [ "$rc" -eq 0 ] && [ "$(names latest-cuda)" = "$old" ] && [ "$(names 1.3-cuda)" = none ] && [ "$(names latest-openvino)" = "$openvino" ]; then
  pass "a GPU image that was not built moves none of its tags"
else fail "no cuda" "rc=$rc $(cat "$REG/out")"; fi

# test_a_digest_missing_from_the_registry_moves_nothing
box missing
rm "$REG/digest/$(key "$cuda")"
run
if [ "$rc" -eq 1 ] && [ "$(moved)" -eq 0 ] && grep -q "no tag was moved" "$REG/out"; then
  pass "a digest missing from the registry fails the run before any tag moves"
else fail "missing digest" "rc=$rc moved=$(moved) $(cat "$REG/out")"; fi

# test_a_run_stopped_half_way_is_safe_to_run_again
box rerun
tag latest "$old"; tag latest-cuda "$old"
echo "$image:latest-cuda" >"$REG/fail_on"
run
first="$rc" half="$(names latest)"
rm "$REG/fail_on"
run
if [ "$first" -eq 1 ] && [ "$half" = "$plain" ] && [ "$rc" -eq 0 ] && [ "$(names latest)" = "$plain" ] && [ "$(names latest-cuda)" = "$cuda" ] \
  && [ "$(names latest-openvino)" = "$openvino" ]; then
  pass "a run stopped half-way, run again, moves every tag"
else fail "rerun" "first=$first half=$half rc=$rc $(cat "$REG/out")"; fi

# test_a_ref_of_another_image_moves_nothing
box other
rc=0
env PATH="$work/bin:$PATH" IMAGE="$image" VERSION=1.3.0 DIGEST="$plain" OPENVINO_DIGEST="" CUDA_DIGEST="" \
  TAGS="$(printf '%s\n' "$image:1.3" "ghcr.io/example/other:latest")" bash "$script" >"$REG/out" 2>&1 || rc=$?
if [ "$rc" -eq 1 ] && [ "$(moved)" -eq 0 ] && grep -q "is not a tag of" "$REG/out"; then pass "a ref of another image moves nothing"
else fail "other image" "rc=$rc moved=$(moved) $(cat "$REG/out")"; fi

# test_a_malformed_gpu_digest_is_refused
box malformed
OV="1.3.0-openvino"
run
if [ "$rc" -eq 1 ] && [ "$(moved)" -eq 0 ]; then pass "a GPU digest that is not sha256 is refused"; else fail "malformed" "rc=$rc"; fi

exit "$failed"
