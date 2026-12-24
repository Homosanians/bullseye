#!/usr/bin/env bash
# Moves a version tag's moving tags (latest for a release; X.Y, and X from 1.0; staging for a prerelease) to the digests the image
# jobs pushed and checked. The promote job in .github/workflows/publish.yml runs it once the release job and the signatures passed.
#
#   IMAGE=ghcr.io/<owner>/bullseye VERSION=1.2.3 DIGEST=sha256:... TAGS="<one ref per line>" \
#   OPENVINO_DIGEST=sha256:...|"" CUDA_DIGEST=sha256:...|"" promote-tags.sh
#
# - TAGS are the plain image's refs, each "$IMAGE:<tag>". Each moves to DIGEST; with a GPU image's digest set, "<tag>-openvino"
#   or "<tag>-cuda" moves to that image's digest. An empty GPU digest (the image was not built, or failed its start check)
#   moves none of its tags.
# - A moving tag never goes back: one that names a newer version than VERSION (deploy/release/semver-newer.sh) stays. The
#   version's own tag, "$IMAGE:$VERSION<suffix>", is not compared.
# - Two passes. First every digest is checked to be in the registry and every tag's move decided, so a missing image fails the
#   run before any tag moves. Then the tags move, each read back. A run that still stops half-way (the registry fails) is safe to
#   run again: a tag already moved names this version, which is not older, so it is pointed at the same digest again.
#
# Exit codes: 0 = every tag moved or stayed; 1 = a check or a move failed (the reason is on standard error, as a GitHub ::error::).
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
sha='^sha256:[0-9a-f]{64}$'

error() { echo "::error::$1" >&2; exit 1; }
for name in IMAGE VERSION DIGEST TAGS; do [ -n "${!name:-}" ] || error "$name is not set"; done
[[ "$DIGEST" =~ $sha ]] || error "DIGEST '$DIGEST' is not sha256:<64 hex>"
OPENVINO_DIGEST="${OPENVINO_DIGEST:-}" CUDA_DIGEST="${CUDA_DIGEST:-}"
for name in OPENVINO_DIGEST CUDA_DIGEST; do
  [ -z "${!name}" ] || [[ "${!name}" =~ $sha ]] || error "$name '${!name}' is not sha256:<64 hex>"
done

# The version a tag names now, from its OCI version label; empty when the tag does not exist yet.
current_version() {
  docker buildx imagetools inspect "$1" --format '{{json .Image}}' 2>/dev/null \
    | grep -oE '"org\.opencontainers\.image\.version":"[^"]+"' | head -n 1 | cut -d'"' -f4 || true
}

# First pass: what moves where.
moves=()
plan() { # plan <ref> <digest> <suffix>
  local ref="$1" digest="$2" suffix="$3" current rc
  if [ "$ref" != "$IMAGE:$VERSION$suffix" ]; then
    current="$(current_version "$ref")"
    if [ -n "$current" ]; then
      rc=0; bash "$here/semver-newer.sh" "$VERSION" "$current" >/dev/null 2>&1 || rc=$?
      if [ "$rc" -eq 1 ]; then echo "::notice::$ref stays at $current, newer than $VERSION"; return 0; fi
      [ "$rc" -eq 0 ] || error "$ref names version '$current', which cannot be compared"
    fi
  fi
  moves+=("$ref $digest")
}
while IFS= read -r ref; do
  [ -n "$ref" ] || continue
  case "$ref" in
    "$IMAGE":*) ;;
    *) error "$ref is not a tag of $IMAGE" ;;
  esac
  plan "$ref" "$DIGEST" ""
  if [ -n "$OPENVINO_DIGEST" ]; then plan "$ref-openvino" "$OPENVINO_DIGEST" -openvino; fi
  if [ -n "$CUDA_DIGEST" ]; then plan "$ref-cuda" "$CUDA_DIGEST" -cuda; fi
done <<<"$TAGS"

for digest in "$DIGEST" "$OPENVINO_DIGEST" "$CUDA_DIGEST"; do
  [ -n "$digest" ] || continue
  got="$(docker buildx imagetools inspect "$IMAGE@$digest" --format '{{.Manifest.Digest}}' 2>/dev/null || true)"
  [ "$got" = "$digest" ] || error "$IMAGE@$digest is not in the registry; no tag was moved"
done

# Second pass: the moves, each read back.
for move in ${moves[@]+"${moves[@]}"}; do
  ref="${move% *}" digest="${move#* }"
  docker buildx imagetools create --tag "$ref" "$IMAGE@$digest" >/dev/null || error "$ref could not be moved to $digest"
  got="$(docker buildx imagetools inspect "$ref" --format '{{.Manifest.Digest}}')" || error "$ref could not be read back"
  [ "$got" = "$digest" ] || error "$ref names $got, not $digest"
  echo "$ref -> $digest"
done
