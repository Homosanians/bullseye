#!/usr/bin/env bash
# semver-newer.sh <candidate> <current>: whether moving a tag from <current> to <candidate> keeps it from going back, by SemVer 2
# precedence (build metadata ignored). The promote job in .github/workflows/publish.yml asks it before it moves latest, X.Y, X or
# staging, so a late run of an older version tag never takes them back.
# Exit codes: 0 = the candidate is the same or newer; 1 = it is older; 2 = an argument is not X.Y.Z[-pre][+build].
set -euo pipefail

semver='^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(-([0-9A-Za-z-]+(\.[0-9A-Za-z-]+)*))?(\+[0-9A-Za-z.-]+)?$'
[ $# -eq 2 ] || { echo "usage: semver-newer.sh <candidate> <current>" >&2; exit 2; }
[[ "$1" =~ $semver ]] || { echo "semver-newer.sh: '$1' is not a version" >&2; exit 2; }
a=("${BASH_REMATCH[1]}" "${BASH_REMATCH[2]}" "${BASH_REMATCH[3]}") a_pre="${BASH_REMATCH[5]}"
[[ "$2" =~ $semver ]] || { echo "semver-newer.sh: '$2' is not a version" >&2; exit 2; }
b=("${BASH_REMATCH[1]}" "${BASH_REMATCH[2]}" "${BASH_REMATCH[3]}") b_pre="${BASH_REMATCH[5]}"

# Big numbers are compared as text of equal length, so nothing overflows.
numeric_cmp() { # prints -1, 0 or 1
  if [ "${#1}" -ne "${#2}" ]; then [ "${#1}" -lt "${#2}" ] && echo -1 || echo 1
  elif [ "$1" = "$2" ]; then echo 0
  elif [[ "$1" < "$2" ]]; then echo -1
  else echo 1; fi
}

for i in 0 1 2; do
  c="$(numeric_cmp "${a[$i]}" "${b[$i]}")"
  [ "$c" -eq 0 ] || { [ "$c" -gt 0 ] && exit 0 || exit 1; }
done

# Equal X.Y.Z: a release is above its prereleases.
[ -n "$a_pre" ] || exit 0
[ -n "$b_pre" ] || exit 1

IFS=. read -r -a ap <<<"$a_pre"
IFS=. read -r -a bp <<<"$b_pre"
for ((i = 0; i < ${#ap[@]} && i < ${#bp[@]}; i++)); do
  x="${ap[$i]}" y="${bp[$i]}"
  [ "$x" = "$y" ] && continue
  if [[ "$x" =~ ^[0-9]+$ ]] && [[ "$y" =~ ^[0-9]+$ ]]; then
    [ "$(numeric_cmp "$x" "$y")" -gt 0 ] && exit 0 || exit 1
  fi
  # Numbers sort below words; words by ASCII.
  if [[ "$x" =~ ^[0-9]+$ ]]; then exit 1; fi
  if [[ "$y" =~ ^[0-9]+$ ]]; then exit 0; fi
  LC_ALL=C
  if [[ "$x" > "$y" ]]; then exit 0; else exit 1; fi
done
# All shared parts equal: more parts are above fewer.
[ "${#ap[@]}" -ge "${#bp[@]}" ] && exit 0 || exit 1
