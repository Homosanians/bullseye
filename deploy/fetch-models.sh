#!/usr/bin/env bash
# The detector model files for the image build (plan D25). The files are not in git: they are the assets of this repository's
# release models-<date>, and src/Bullseye.Ai.Inference/models.json pins each one by SHA-256. Every path that builds the image
# runs this first; the Dockerfile's models stage then runs it again, offline, with --stage.
#
#   deploy/fetch-models.sh                  puts every file models.json names in models/ (git-ignored) at its pinned hash,
#                                           downloading only what is missing or differs. Running it again changes nothing.
#                                           The token is GH_TOKEN or GITHUB_TOKEN (the release is private); gh's own sign-in
#                                           does when neither is set and gh is installed.
#   deploy/fetch-models.sh --list <file|->  prints "<name> <file> <sha256>" for each entry of a models.json with a file
#   deploy/fetch-models.sh --stage <context> <out>
#                                           the image build: checks <context>/models/ against the models.json, and copies the
#                                           files and models.json to <out>/models/ and each entry's licence, card and
#                                           SOURCE.txt to <out>/licenses/models/<name>/. Never downloads.
# Exits 1 with the reason when a file is missing, its hash differs or the download fails; 2 on bad arguments.
set -euo pipefail

# The release the files are attached to, and its repository. A new export is a new release and new hashes in models.json.
release=models-2026-10-25
repository="${GITHUB_REPOSITORY:-Homosanians/bullseye}"
models_json=src/Bullseye.Ai.Inference/models.json

fail() { echo "fetch-models: $1" >&2; exit 1; }

# models.json has // comments, so it is read here line by line and not as JSON: each entry's "name", then its "file" and
# "sha256" (an entry without a file, such as colorblob's, is skipped). Prints "<name> <file> <sha256>".
list() {
  awk '
    { sub(/\r$/, "") }
    /^[[:space:]]*\/\// { next }
    {
      line = $0
      while (match(line, /"(name|file|sha256)"[[:space:]]*:[[:space:]]*"[^"]*"/)) {
        pair = substr(line, RSTART, RLENGTH)
        line = substr(line, RSTART + RLENGTH)
        key = pair; sub(/^"/, "", key); sub(/".*$/, "", key)
        value = pair; sub(/^"[a-z0-9]*"[[:space:]]*:[[:space:]]*"/, "", value); sub(/"$/, "", value)
        if (key == "name" && file == "") { name = value }
        else if (key == "file") { file = value }
        else if (key == "sha256") {
          if (name == "" || file == "") { print "an sha256 without its entry name or file: " value > "/dev/stderr"; bad = 1 }
          else if (value !~ /^[0-9a-f]+$/ || length(value) != 64) { print "the sha256 of " name " is not 64 hex digits: " value > "/dev/stderr"; bad = 1 }
          else if (file ~ /\// || file ~ /^\./) { print "the file of " name " is not a plain file name: " file > "/dev/stderr"; bad = 1 }
          else { print name, file, value }
          name = ""; file = ""
        }
      }
    }
    END { exit bad }
  ' "$1"
}

hash_of() { sha256sum "$1" | cut -d' ' -f1 | tr -d '\\*'; }

# download <file> <to>: the release asset, through gh when it is installed, else through the API with curl and the token.
download() {
  if command -v gh >/dev/null 2>&1; then
    gh release download "$release" --repo "$repository" --pattern "$1" --output "$2" --clobber
    return
  fi
  local token="${GH_TOKEN:-${GITHUB_TOKEN:-}}" api="https://api.github.com/repos/$repository" url
  [ -n "$token" ] || fail "neither gh nor GH_TOKEN/GITHUB_TOKEN: cannot download $1 from the private release $release"
  # The release's assets as "<api url> <name>" pairs: in the API's answer each asset's "url" comes before its "name".
  url="$(curl --silent --show-error --fail --location -H "Authorization: Bearer $token" -H 'Accept: application/vnd.github+json' \
      "$api/releases/tags/$release" |
    grep -o -E '"url": *"[^"]*/releases/assets/[0-9]+"|"name": *"[^"]*"' |
    awk -v want="$1" '/"url"/ { sub(/^"url": *"/, ""); sub(/"$/, ""); url = $0; next }
                      /"name"/ { sub(/^"name": *"/, ""); sub(/"$/, ""); if (url != "" && $0 == want) { print url; exit } url = "" }')" ||
    fail "cannot read the release $release of $repository"
  [ -n "$url" ] || fail "the release $release of $repository has no asset $1"
  curl --silent --show-error --fail --location -H "Authorization: Bearer $token" -H 'Accept: application/octet-stream' --output "$2" "$url"
}

case "${1:-}" in
  --list)
    [ $# = 2 ] || { echo "usage: deploy/fetch-models.sh --list <models.json|->" >&2; exit 2; }
    if [ "$2" = - ]; then list /dev/stdin; else list "$2"; fi
    ;;

  --stage)
    [ $# = 3 ] || { echo "usage: deploy/fetch-models.sh --stage <context> <out>" >&2; exit 2; }
    context="$2"; out="$3"
    [ -d "$context/models" ] || fail "the build context has no models/ folder: run deploy/fetch-models.sh before building the image"
    entries="$(list "$context/$models_json")" || fail "$models_json cannot be read"
    [ -n "$entries" ] || fail "$models_json names no model file"
    mkdir -p "$out/models"
    cp "$context/$models_json" "$out/models/models.json"
    while read -r name file sha; do
      [ -f "$context/models/$file" ] || fail "models/$file ($name) is missing: run deploy/fetch-models.sh before building the image"
      actual="$(hash_of "$context/models/$file")"
      [ "$actual" = "$sha" ] || fail "models/$file ($name) has the SHA-256 $actual, not $sha as models.json pins it: run deploy/fetch-models.sh"
      cp "$context/models/$file" "$out/models/$file"
      # The licence and the model card are kept in the repository (deploy/licenses/models/<name>/); SOURCE.txt is written here.
      licences="$context/deploy/licenses/models/$name"
      [ -s "$licences/LICENSE" ] && [ -s "$licences/MODEL.md" ] || fail "deploy/licenses/models/$name/ needs the model's LICENSE and MODEL.md"
      mkdir -p "$out/licenses/models/$name"
      cp "$licences/LICENSE" "$licences/MODEL.md" "$out/licenses/models/$name/"
      cat >"$out/licenses/models/$name/SOURCE.txt" <<TXT
The detector model $name, as shipped in /app/models.

Release:  https://github.com/$repository/releases/tag/$release
File:     $file
SHA-256:  $sha

The file is the release's asset as it was exported (MODEL.md says how and from which weights), checked against the SHA-256
above when the image was built. Its licence is LICENSE beside this file; nothing in the file was changed.
TXT
    done <<<"$entries"
    ;;

  "")
    root="$(cd "$(dirname "$0")/.." && pwd)"
    entries="$(list "$root/$models_json")" || fail "$models_json cannot be read"
    [ -n "$entries" ] || fail "$models_json names no model file"
    mkdir -p "$root/models"
    while read -r name file sha; do
      target="$root/models/$file"
      if [ -f "$target" ] && [ "$(hash_of "$target")" = "$sha" ]; then
        echo "fetch-models: models/$file ($name) is at its pinned hash"
        continue
      fi
      echo "fetch-models: downloading $file ($name) from the release $release"
      rm -f "$target.part"
      download "$file" "$target.part" </dev/null || { rm -f "$target.part"; fail "the download of $file from the release $release failed"; }
      actual="$(hash_of "$target.part")"
      [ "$actual" = "$sha" ] || { rm -f "$target.part"; fail "$file from the release $release has the SHA-256 $actual, not $sha as models.json pins it"; }
      mv -f "$target.part" "$target"
    done <<<"$entries"
    ;;

  *)
    echo "usage: deploy/fetch-models.sh [--list <models.json|-> | --stage <context> <out>]" >&2
    exit 2
    ;;
esac
