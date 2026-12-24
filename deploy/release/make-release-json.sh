#!/usr/bin/env bash
# Writes a release's manifest, release.json, to standard output. The release job in .github/workflows/publish.yml runs
# it on a version tag, with the digest it pushed and what the built image's two hosts say with --release-facts; the version
# check and the updater read the result from the release's assets.
#
#   make-release-json.sh --version 1.2.3 --channel stable|staging --image ghcr.io/<owner>/bullseye --image-digest sha256:<64 hex>
#     --updater-digest sha256:<64 hex>|none --openvino-digest sha256:<64 hex>|none --cuda-digest sha256:<64 hex>|none
#     --control-facts <file> --media-facts <file> --compose-file <docker-compose.yml>
#     --min-upgrade-from 1.0.0 --breaking true|false [--notes-file <upgrade notes>] --notes https://github.com/...
#     --published 2026-12-01T00:00:00Z
#
# - Every value is checked before anything is written, so nothing reaches the JSON unchecked and no JSON tool is needed.
# - --updater-digest none: no updater image is published yet; the manifest says null.
# - --openvino-digest and --cuda-digest: the GPU images (tags <version>-openvino, <version>-cuda), amd64 only; none for a
#   release built without one, which the manifest says as null, so an install on that GPU stays on the CPU image.
# - compose is the compose file's x-bullseye-compose contract, never given by hand.
# - The facts files are the hosts' one-line output, {"control":N,"contracts":{"api":"vN","mediaControl":N,"aiHost":N}} and
#   {"index":N} (ReleaseFacts, MediaReleaseFacts); any other shape is refused, so a new fact needs this script changed too.
# - A breaking release needs its upgrade notes: --notes-file with an "## Upgrade notes" heading.
#
# Exit codes: 0 = written; 1 = a release check failed (the reason is on standard error); 2 = an argument is missing or malformed.
set -euo pipefail

usage() { echo "make-release-json.sh: $1 (see the header of $0)" >&2; exit 2; }
refuse() { echo "make-release-json.sh: $1" >&2; exit 1; }

semver='(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(-[0-9A-Za-z-]+(\.[0-9A-Za-z-]+)*)?'
sha='sha256:[0-9a-f]{64}'

version="" channel="" image="" digest="" updater="" openvino="" cuda="" control_facts="" media_facts="" compose_file=""
min_from="" breaking="" notes_file="" notes="" published=""
while [ $# -gt 0 ]; do
  [ $# -ge 2 ] || usage "$1 needs a value"
  case "$1" in
    --version) version="$2" ;;
    --channel) channel="$2" ;;
    --image) image="$2" ;;
    --image-digest) digest="$2" ;;
    --updater-digest) updater="$2" ;;
    --openvino-digest) openvino="$2" ;;
    --cuda-digest) cuda="$2" ;;
    --control-facts) control_facts="$2" ;;
    --media-facts) media_facts="$2" ;;
    --compose-file) compose_file="$2" ;;
    --min-upgrade-from) min_from="$2" ;;
    --breaking) breaking="$2" ;;
    --notes-file) notes_file="$2" ;;
    --notes) notes="$2" ;;
    --published) published="$2" ;;
    *) usage "unknown argument $1" ;;
  esac
  shift 2
done

for pair in "version:$version" "channel:$channel" "image:$image" "image-digest:$digest" "updater-digest:$updater" \
  "openvino-digest:$openvino" "cuda-digest:$cuda" \
  "control-facts:$control_facts" "media-facts:$media_facts" "compose-file:$compose_file" "min-upgrade-from:$min_from" \
  "breaking:$breaking" "notes:$notes" "published:$published"; do
  [ -n "${pair#*:}" ] || usage "--${pair%%:*} is required"
done

[[ "$version" =~ ^${semver}$ ]] || usage "--version '$version' is not X.Y.Z[-prerelease] (no v)"
[[ "$min_from" =~ ^${semver}$ ]] || usage "--min-upgrade-from '$min_from' is not X.Y.Z[-prerelease]"
[[ "$channel" =~ ^(stable|staging)$ ]] || usage "--channel '$channel' is not stable or staging"
[[ "$image" =~ ^[a-z0-9.-]+(/[a-z0-9._-]+)+$ ]] || usage "--image '$image' is not a lowercase image path without a tag"
[[ "$digest" =~ ^${sha}$ ]] || usage "--image-digest '$digest' is not sha256:<64 hex>"
[[ "$updater" =~ ^(${sha}|none)$ ]] || usage "--updater-digest '$updater' is not sha256:<64 hex> or none"
[[ "$openvino" =~ ^(${sha}|none)$ ]] || usage "--openvino-digest '$openvino' is not sha256:<64 hex> or none"
[[ "$cuda" =~ ^(${sha}|none)$ ]] || usage "--cuda-digest '$cuda' is not sha256:<64 hex> or none"
[[ "$breaking" =~ ^(true|false)$ ]] || usage "--breaking '$breaking' is not true or false"
[[ "$notes" =~ ^https://github\.com/[A-Za-z0-9._/-]+$ ]] || usage "--notes '$notes' is not a github.com link"
[[ "$published" =~ ^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}Z$ ]] || usage "--published '$published' is not UTC, YYYY-MM-DDTHH:MM:SSZ"
for file in "$control_facts" "$media_facts" "$compose_file"; do
  [ -f "$file" ] || usage "no file $file"
done
if [ -n "$notes_file" ] && [ ! -f "$notes_file" ]; then usage "no file $notes_file"; fi

# The release checks.
if [[ "$version" == *-* ]]; then
  [ "$channel" = staging ] || refuse "$version is a prerelease: its channel is staging, not $channel"
else
  [ "$channel" = stable ] || refuse "$version is a release: its channel is stable, not $channel"
fi
if [ "$breaking" = true ]; then
  [ -n "$notes_file" ] || refuse "a breaking release needs its upgrade notes (--notes-file)"
  grep -qE '^## Upgrade notes[[:space:]]*$' "$notes_file" || refuse "a breaking release needs an '## Upgrade notes' heading in $notes_file"
fi

# A JSON number: no leading zero, no sign. Each one is a group of its own, so BASH_REMATCH counts them in order.
n='(0|[1-9][0-9]*)'

contracts="$(sed -n 's/^x-bullseye-compose:[[:space:]]*\([^[:space:]]*\)[[:space:]]*$/\1/p' "$compose_file" | tr -d '\r')"
[ -n "$contracts" ] || refuse "$compose_file has no x-bullseye-compose: N line (the version of the compose contract, which an update checks before it installs)"
[ "$(wc -l <<<"$contracts")" -eq 1 ] || refuse "$compose_file has more than one x-bullseye-compose line"
[[ "$contracts" =~ ^${n}$ ]] || refuse "$compose_file's x-bullseye-compose is '$contracts', not a number"
compose="$contracts"

control_line="$(tr -d '\r\n' <"$control_facts")"
control_shape="^[{]\"control\":$n,\"contracts\":[{]\"api\":\"(v[1-9][0-9]*)\",\"mediaControl\":$n,\"aiHost\":${n}[}][}]$"
[[ "$control_line" =~ $control_shape ]] || refuse "$control_facts is not what the control host's --release-facts prints: $control_line"
control="${BASH_REMATCH[1]}" api="${BASH_REMATCH[2]}" media_control="${BASH_REMATCH[3]}" ai_host="${BASH_REMATCH[4]}"
media_line="$(tr -d '\r\n' <"$media_facts")"
media_shape="^[{]\"index\":${n}[}]$"
[[ "$media_line" =~ $media_shape ]] || refuse "$media_facts is not what the media core's --release-facts prints: $media_line"
index="${BASH_REMATCH[1]}"

as_json() { if [ "$1" = none ]; then echo null; else echo "\"$1\""; fi; }
updater_json="$(as_json "$updater")" openvino_json="$(as_json "$openvino")" cuda_json="$(as_json "$cuda")"

cat <<EOF
{
  "version": "$version",
  "channel": "$channel",
  "published": "$published",
  "image": "$image",
  "digest": "$digest",
  "updaterDigest": $updater_json,
  "openvinoDigest": $openvino_json,
  "cudaDigest": $cuda_json,
  "minUpgradeFrom": "$min_from",
  "compose": $compose,
  "schemas": { "control": $control, "index": $index },
  "contracts": { "api": "$api", "mediaControl": $media_control, "aiHost": $ai_host },
  "breaking": $breaking,
  "notes": "$notes"
}
EOF
