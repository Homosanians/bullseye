#!/usr/bin/env bash
# The detector model files for the image build. The files are not in git: they are the assets of this repository's
# release models-<date>, and src/Bullseye.Ai.Inference/models.json pins each one by SHA-256. Every path that builds the image
# runs this first; the Dockerfile's models stage then runs it again, offline, with --stage.
#
# The image ships only the default model, the entry models.json's "default" names; the others are listed in
# models.json and their files come later from an admin.
#
#   deploy/fetch-models.sh                  puts the default model's file in models/ (git-ignored) at its pinned hash,
#                                           downloading it only when it is missing or differs. Running it again changes nothing.
#                                           It downloads through gh when gh is installed, else with GH_TOKEN or GITHUB_TOKEN,
#                                           else without a sign-in, which works for a public repository.
#   deploy/fetch-models.sh --list <file|->  prints "<name> <file> <sha256>" for each entry of a models.json with a file
#   deploy/fetch-models.sh --default <file|->  the same for the default entry only: the one the image ships
#   deploy/fetch-models.sh --stage <context> <out>
#                                           the image build: checks the default model's file in <context>/models/ against the
#                                           models.json, and copies it and models.json to <out>/models/ and its licence, card
#                                           and SOURCE.txt to <out>/licenses/models/<name>/. Never downloads.
# Exits 1 with the reason when a file is missing, its hash differs or the download fails; 2 on bad arguments.
set -euo pipefail

# The release the files are attached to, and its repository. A new export is a new release and new hashes in models.json.
# It is never the repository's Latest release, which releases/latest/download/install.sh must find as the app's:
#   gh release create models-<date> --latest=false --title "Detector models <date>" --notes "..." <files>
release=models-2026-11-19
repository="${GITHUB_REPOSITORY:-Homosanians/bullseye}"
models_json=src/Bullseye.Ai.Inference/models.json

fail() { echo "fetch-models: $1" >&2; exit 1; }

# models.json has // comments, so it is read here line by line and not as JSON: each entry's "name", then its "file" and
# "sha256" (an entry without a file, such as colorblob's, is skipped). Prints "<name> <file> <sha256>". An entry whose file
# has no sha256 is refused where it ends (at the next entry's name, or at the end), so that its name is never paired with
# the next entry's file or hash.
list() {
  awk '
    function refuse(why) { print "fetch-models: " why > "/dev/stderr"; bad = 1 }
    function no_hash() { if (file != "") refuse("the entry " name " names the file " file " but no sha256") }
    { sub(/\r$/, "") }
    /^[[:space:]]*\/\// { next }
    {
      line = $0
      while (match(line, /"(name|file|sha256)"[[:space:]]*:[[:space:]]*"[^"]*"/)) {
        pair = substr(line, RSTART, RLENGTH)
        line = substr(line, RSTART + RLENGTH)
        key = pair; sub(/^"/, "", key); sub(/".*$/, "", key)
        value = pair; sub(/^"[a-z0-9]*"[[:space:]]*:[[:space:]]*"/, "", value); sub(/"$/, "", value)
        if (key == "name") { no_hash(); name = value; file = "" }
        else if (key == "file") {
          if (file != "") refuse("the entry " name " names two files, " file " and " value)
          file = value
        }
        else {
          if (name == "" || file == "") refuse("an sha256 without its entry name or file: " value)
          else if (value !~ /^[0-9a-f]+$/ || length(value) != 64) refuse("the sha256 of " name " is not 64 hex digits: " value)
          else if (file ~ /\// || file ~ /^\./) refuse("the file of " name " is not a plain file name: " file)
          else print name, file, value
          name = ""; file = ""
        }
      }
    }
    END { no_hash(); exit bad }
  ' "$1"
}

# The entry the image ships: only the one models.json's "default" names. The other entries
# stay in models.json; their files come later, from an admin, and until then the registry lists them as not present.
# Prints "<name> <file> <sha256>"; every entry is still read, so a malformed one fails here too.
shipped() {
  local text entries name
  # Standard input is read as it is: Git Bash cannot reopen /dev/stdin when it is a here-string.
  if [ "$1" = /dev/stdin ]; then text="$(tr -d '\r')"; else text="$(tr -d '\r' < "$1")"; fi
  entries="$(list /dev/stdin <<<"$text")" || return 1
  name="$(sed -n -e '/^[[:space:]]*\/\//d' -e 's/^[[:space:]]*"default"[[:space:]]*:[[:space:]]*"\([^"]*\)".*/\1/p' <<<"$text" | head -n 1)"
  [ -n "$name" ] || { echo "fetch-models: models.json names no default model" >&2; return 1; }
  awk -v want="$name" '$1 == want { print; found = 1 } END { exit !found }' <<<"$entries" ||
    { echo "fetch-models: the default model $name has no entry with a file and a sha256" >&2; return 1; }
}

hash_of() { sha256sum "$1" | cut -d' ' -f1 | tr -d '\\*'; }

# download <file> <to>: the release asset, through gh when it is installed, else through the API with curl and the token,
# else from the public download address.
download() {
  if command -v gh >/dev/null 2>&1; then
    gh release download "$release" --repo "$repository" --pattern "$1" --output "$2" --clobber
    return
  fi
  local token="${GH_TOKEN:-${GITHUB_TOKEN:-}}" api="https://api.github.com/repos/$repository" url
  # With no sign-in, the public download address: a public repository's release assets need none.
  if [ -z "$token" ]; then
    curl --silent --show-error --fail --location --output "$2" "https://github.com/$repository/releases/download/$release/$1"
    return
  fi
  # The token goes to curl on its standard input (-H @-), never on its command line, where other users could read it.
  # The release's assets as "<api url> <name>" pairs: in the API's answer each asset's "url" comes before its "name".
  url="$(printf 'Authorization: Bearer %s\n' "$token" |
    curl --silent --show-error --fail --location -H @- -H 'Accept: application/vnd.github+json' "$api/releases/tags/$release" |
    grep -o -E '"url": *"[^"]*/releases/assets/[0-9]+"|"name": *"[^"]*"' |
    awk -v want="$1" '/"url"/ { sub(/^"url": *"/, ""); sub(/"$/, ""); url = $0; next }
                      /"name"/ { sub(/^"name": *"/, ""); sub(/"$/, ""); if (url != "" && $0 == want) { print url; exit } url = "" }')" ||
    fail "cannot read the release $release of $repository"
  [ -n "$url" ] || fail "the release $release of $repository has no asset $1"
  printf 'Authorization: Bearer %s\n' "$token" |
    curl --silent --show-error --fail --location -H @- -H 'Accept: application/octet-stream' --output "$2" "$url"
}

case "${1:-}" in
  --list)
    [ $# = 2 ] || { echo "usage: deploy/fetch-models.sh --list <models.json|->" >&2; exit 2; }
    if [ "$2" = - ]; then list /dev/stdin; else list "$2"; fi
    ;;

  --default)
    [ $# = 2 ] || { echo "usage: deploy/fetch-models.sh --default <models.json|->" >&2; exit 2; }
    if [ "$2" = - ]; then shipped /dev/stdin; else shipped "$2"; fi
    ;;

  --stage)
    [ $# = 3 ] || { echo "usage: deploy/fetch-models.sh --stage <context> <out>" >&2; exit 2; }
    context="$2"; out="$3"
    [ -d "$context/models" ] || fail "the build context has no models/ folder: run deploy/fetch-models.sh before building the image"
    entries="$(shipped "$context/$models_json")" || fail "$models_json has no default model the image can ship"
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
    entries="$(shipped "$root/$models_json")" || fail "$models_json has no default model the image can ship"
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
    echo "usage: deploy/fetch-models.sh [--list <models.json|-> | --default <models.json|-> | --stage <context> <out>]" >&2
    exit 2
    ;;
esac
