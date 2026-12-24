#!/usr/bin/env bash
# What the repository's tags say, one tag a line on standard input. .github/workflows/staging.yml and publish.yml ask it.
#
#   release-tags.sh next-staging <count>          the version of a build of main: the newest release's X.Y, its Z plus one, then
#                                                 -staging.<count>. It is above that release and below every later one, so a
#                                                 server on staging moves on to the next release too.
#   release-tags.sh previous <version>            the tag of the newest release below <version>, or nothing
#   release-tags.sh old-staging <keep> <current>  the staging builds beyond the newest <keep>, the oldest first, never <current>.
#                                                 What it names is deleted, so only exactly vX.Y.Z-staging.N is ever named: no
#                                                 release, no other prerelease, no models-<date>.
#
# Exit codes: 0 = answered; 1 = no release to count from; 2 = an argument is missing or malformed.
set -euo pipefail
n='(0|[1-9][0-9]{0,8})'

usage() { echo "release-tags.sh: $1 (see the header of $0)" >&2; exit 2; }
# Tags as "X Y Z N tag", sorted by number. Releases have N 0, and staging builds their own.
releases() { { grep -E "^v$n\.$n\.$n\$" || true; } | sed -E 's/^v([0-9]+)\.([0-9]+)\.([0-9]+)$/\1 \2 \3 0 &/' | sort -k1,1n -k2,2n -k3,3n; }
builds() { { grep -E "^v$n\.$n\.$n-staging\.$n\$" || true; } | sed -E 's/^v([0-9]+)\.([0-9]+)\.([0-9]+)-staging\.([0-9]+)$/\1 \2 \3 \4 &/' | sort -u -k1,1n -k2,2n -k3,3n -k4,4n; }

tags="$(cat)"
case "${1:-}" in
  next-staging)
    [ $# -eq 2 ] && [[ "$2" =~ ^$n$ ]] || usage "next-staging needs the count of commits"
    newest="$(releases <<<"$tags" | tail -n 1)"
    [ -n "$newest" ] || { echo "release-tags.sh: no release vX.Y.Z to count from" >&2; exit 1; }
    read -r x y z _ <<<"$newest"
    echo "$x.$y.$((z + 1))-staging.$2"
    ;;
  previous)
    [ $# -eq 2 ] && [[ "$2" =~ ^$n\.$n\.$n(-[0-9A-Za-z.-]+)?$ ]] || usage "previous needs a version X.Y.Z[-pre]"
    x="${BASH_REMATCH[1]}" y="${BASH_REMATCH[2]}" z="${BASH_REMATCH[3]}"
    # A prerelease of X.Y.Z is below X.Y.Z, so the same rule serves both.
    releases <<<"$tags" | awk -v x="$x" -v y="$y" -v z="$z" \
      '$1 < x || ($1 == x && ($2 < y || ($2 == y && $3 < z))) { last = $5 } END { if (last != "") print last }'
    ;;
  old-staging)
    [ $# -eq 3 ] && [[ "$2" =~ ^[1-9][0-9]{0,3}$ ]] || usage "old-staging needs how many to keep, 1 or more, and the current build"
    [[ "$3" =~ ^v$n\.$n\.$n-staging\.$n$ ]] || usage "'$3' is not a staging build's tag"
    builds <<<"$tags" | awk -v keep="$2" -v current="$3" '{ tag[NR] = $5 } END { for (i = 1; i <= NR - keep; i++) if (tag[i] != current) print tag[i] }'
    ;;
  *) usage "unknown command '${1:-}'" ;;
esac
