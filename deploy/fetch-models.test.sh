#!/usr/bin/env bash
# Tests of deploy/fetch-models.sh that need no network and no Docker: how it reads models.json (--list) and how the
# image build's check (--stage) refuses an entry it cannot pair. Run: bash deploy/fetch-models.test.sh
set -uo pipefail
script="$(cd "$(dirname "$0")" && pwd)/fetch-models.sh"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
failed=0
pass() { echo "PASS $1"; }
fail() { echo "FAIL $1: $2"; failed=1; }

sha_a=0174f479b56ed842258ab846d705e504a9ba7407aede3d814377bfc0914bd6aa
sha_b=4a2d460edac45ab1d1e2c29214e082dae57bc4832c85d7b19715e00342d6586a
sha_c=c5c2d13e59ae883e6af3b45daea64af4833a4951c92d116ec270d9ddbe998063
# The SHA-256 of an empty file: the build check's fixtures are empty files.
empty=e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855
# entry <name> <file> [<sha256>]: one entry as models.json writes it; without a hash, the entry has none.
entry() {
  printf '    {\n      "name": "%s",\n      "family": "yolo",\n      "file": "%s",\n' "$1" "$2"
  [ -n "${3:-}" ] && printf '      "sha256": "%s",\n' "$3"
  printf '      "classes": [ { "index": 0, "source": "person", "label": "person" } ]\n    }'
}
# registry <entry>...: a models.json with a comment line on top, as the real one has.
registry() {
  printf '// The built-in models.\n{\n  "default": "a",\n  "models": [\n'
  local first=1
  for each in "$@"; do
    [ "$first" = 1 ] || printf ',\n'
    first=0
    printf '%s' "$each"
  done
  printf '\n  ]\n}\n'
}
# stage <models.json text> [<name>...]: runs --stage on a context ($work/context) where the named entries' files and
# licences are present (default: a, b and c); prints its output. What it built is in $work/context/out.
stage() {
  local context="$work/context" text="$1"
  shift
  rm -rf "$context"
  mkdir -p "$context/src/Bullseye.Ai.Inference" "$context/models"
  printf '%s' "$text" > "$context/src/Bullseye.Ai.Inference/models.json"
  local names=("$@")
  [ ${#names[@]} = 0 ] && names=(a b c)
  for name in "${names[@]}"; do
    : > "$context/models/$name.onnx"
    mkdir -p "$context/deploy/licenses/models/$name"
    echo licence > "$context/deploy/licenses/models/$name/LICENSE"
    echo card > "$context/deploy/licenses/models/$name/MODEL.md"
  done
  bash "$script" --stage "$context" "$context/out" 2>&1
}

# Every_entry_with_a_file_and_a_hash_is_listed_in_order
out="$(registry "$(entry a a.onnx $sha_a)" "$(entry b b.onnx $sha_b)" | bash "$script" --list - 2>&1)"
if [ $? = 0 ] && [ "$out" = "a a.onnx $sha_a
b b.onnx $sha_b" ]; then pass Every_entry_with_a_file_and_a_hash_is_listed_in_order
else fail Every_entry_with_a_file_and_a_hash_is_listed_in_order "$out"; fi

# A_last_entry_with_a_file_and_no_hash_fails_the_list
out="$(registry "$(entry a a.onnx $sha_a)" "$(entry b b.onnx)" | bash "$script" --list - 2>&1)"
if [ $? != 0 ] && [[ "$out" == *"b"*"no sha256"* ]]; then pass A_last_entry_with_a_file_and_no_hash_fails_the_list
else fail A_last_entry_with_a_file_and_no_hash_fails_the_list "exit 0 or no reason: $out"; fi

# A_middle_entry_with_a_file_and_no_hash_fails_the_list_and_never_takes_the_next_entrys_hash
out="$(registry "$(entry a a.onnx $sha_a)" "$(entry b b.onnx)" "$(entry c c.onnx $sha_c)" | bash "$script" --list - 2>&1)"
if [ $? != 0 ] && [[ "$out" == *"b"*"no sha256"* ]] && [[ "$out" != *"b c.onnx"* ]]; then
  pass A_middle_entry_with_a_file_and_no_hash_fails_the_list_and_never_takes_the_next_entrys_hash
else fail A_middle_entry_with_a_file_and_no_hash_fails_the_list_and_never_takes_the_next_entrys_hash "$out"; fi

# An_entry_without_a_file_or_a_hash_is_skipped (a family that needs no file, such as colorblob)
out="$(registry "$(printf '    {\n      "name": "blob",\n      "family": "colorblob",\n      "file": null\n    }')" "$(entry a a.onnx $sha_a)" | bash "$script" --list - 2>&1)"
if [ $? = 0 ] && [ "$out" = "a a.onnx $sha_a" ]; then pass An_entry_without_a_file_or_a_hash_is_skipped
else fail An_entry_without_a_file_or_a_hash_is_skipped "$out"; fi

# The_build_check_refuses_a_last_entry_with_no_hash
out="$(stage "$(registry "$(entry a a.onnx $empty)" "$(entry b b.onnx)")")"
if [ $? != 0 ] && [[ "$out" == *"no sha256"* ]]; then pass The_build_check_refuses_a_last_entry_with_no_hash
else fail The_build_check_refuses_a_last_entry_with_no_hash "$out"; fi

# The_build_check_refuses_a_middle_entry_with_no_hash
out="$(stage "$(registry "$(entry a a.onnx $empty)" "$(entry b b.onnx)" "$(entry c c.onnx $empty)")")"
if [ $? != 0 ] && [[ "$out" == *"no sha256"* ]]; then pass The_build_check_refuses_a_middle_entry_with_no_hash
else fail The_build_check_refuses_a_middle_entry_with_no_hash "$out"; fi

# Only the default model ships: the other entries stay in models.json, their files are not in the image.
# Only_the_default_entry_is_shipped
# Given on a here-string, as deploy/smoke.sh gives it, not only on a pipe.
out="$(bash "$script" --default - 2>&1 <<<"$(registry "$(entry a a.onnx $sha_a)" "$(entry b b.onnx $sha_b)")")"
if [ $? = 0 ] && [ "$out" = "a a.onnx $sha_a" ]; then pass Only_the_default_entry_is_shipped
else fail Only_the_default_entry_is_shipped "$out"; fi

# A_default_that_names_no_entry_with_a_file_fails
out="$(registry "$(entry b b.onnx $sha_b)" | bash "$script" --default - 2>&1)"
if [ $? != 0 ] && [[ "$out" == *"default"* ]]; then pass A_default_that_names_no_entry_with_a_file_fails
else fail A_default_that_names_no_entry_with_a_file_fails "exit 0 or no reason: $out"; fi

# The_build_takes_only_the_default_model_and_its_licence_and_needs_no_other_file
out="$(stage "$(registry "$(entry a a.onnx $empty)" "$(entry b b.onnx $sha_b)")" a)"
code=$?
built="$(cd "$work/context/out" 2>/dev/null && find . -type f | sort | tr '\n' ' ')"
if [ "$code" = 0 ] && [ "$built" = "./licenses/models/a/LICENSE ./licenses/models/a/MODEL.md ./licenses/models/a/SOURCE.txt ./models/a.onnx ./models/models.json " ]; then
  pass The_build_takes_only_the_default_model_and_its_licence_and_needs_no_other_file
else fail The_build_takes_only_the_default_model_and_its_licence_and_needs_no_other_file "exit $code, built: $built $out"; fi

# A_build_with_neither_gh_nor_a_token_downloads_the_public_release_asset_without_a_sign_in
# A copy of the script in a tree of its own, a PATH with the tools it needs but no gh, and a curl that records its
# arguments and writes an empty file (the fixture's hash is the empty file's).
tree="$work/public"
mkdir -p "$tree/deploy" "$tree/src/Bullseye.Ai.Inference" "$tree/bin"
cp "$script" "$tree/deploy/fetch-models.sh"
registry "$(entry a a.onnx $empty)" > "$tree/src/Bullseye.Ai.Inference/models.json"
for tool in awk sha256sum cut tr mkdir rm mv cat dirname grep head sed; do
  printf '#!%s\nexec %s "$@"\n' "$(command -v bash)" "$(command -v "$tool")" > "$tree/bin/$tool"
done
cat > "$tree/bin/curl" <<CURL
#!$(command -v bash)
printf '%s\n' "\$@" > "$tree/curl.args"
while [ \$# -gt 0 ]; do if [ "\$1" = --output ]; then : > "\$2"; fi; shift; done
CURL
chmod +x "$tree/bin/"*
out="$(cd "$tree" && env -u GH_TOKEN -u GITHUB_TOKEN PATH="$tree/bin" "$(command -v bash)" deploy/fetch-models.sh 2>&1)"
code=$?
args="$(cat "$tree/curl.args" 2>/dev/null)"
if [ "$code" = 0 ] && [ -f "$tree/models/a.onnx" ] &&
  [[ "$args" == *"https://github.com/Homosanians/bullseye/releases/download/"*"/a.onnx"* ]] && [[ "$args" != *Authorization* ]]; then
  pass A_build_with_neither_gh_nor_a_token_downloads_the_public_release_asset_without_a_sign_in
else fail A_build_with_neither_gh_nor_a_token_downloads_the_public_release_asset_without_a_sign_in "exit $code: $out $args"; fi

exit $failed
