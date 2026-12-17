#!/usr/bin/env bash
# bullseye-updater: the opt-in sidecar that installs a new release of Bullseye when an admin (or the schedule) asks, backs up
# first and rolls back when the new release does not record again. It is the only container that holds the Docker
# socket; Bullseye itself never does. The Updating page (docs/src/content/docs/updating.md) says what it does for users.
#
# What it may touch, and nothing else:
# - this compose project's own services, bullseye and bullseye-updater, through the install's own compose file and .env;
# - images of its own repository (BULLSEYE_IMAGE_REPO and that name with -updater), pulled by the digest a verified
#   release.json names; the only container it starts outside compose is its own new image, by digest, to replace itself;
# - the data volume, for the backup and the restore; the updates volume, for the files it shares with Bullseye.
#
# How it is asked: Bullseye writes /updates/request.json, {"id": <ULID>, "target": <X.Y.Z[-pre]>, "requestedBy": <the admin's user
# id, 32 lower-case hex digits, or "schedule">, "at": <ISO 8601 time>}, those four members in that order and nothing else. Anything else is refused unread
# beyond its shape: the app can ask for a version, never pass a command, a path or an image. An id handled once is ignored.
# What it says back, in /updates: status.json {id, state, step, from, to, error, at} after every step, updater.json
# {version, at} every 10 s, and its journal (journal.json), so a restart mid-update finishes or rolls back.
#
# The steps (each written to the journal and the status before it runs):
#   resolving   release.json of the target, its SHA256SUMS and their signature (the install script's rules: from 0.1.0 on,
#               prereleases too, a verifying signature is required); then the update gate's preflight in the running
#               container (--update-check preflight, exit 3 to 8 refuse: schema, min-upgrade-from, compose, ai-contract,
#               downgrade, space);
#   verifying   the image's signature, the pull by digest; the gate's snapshot and the running release's index schema;
#   stopping    docker compose stop bullseye (its 30 s grace closes the recordings' segments);
#   backing-up  the data volume without models/, backups/ and run/ into backups/update-<from>-to-<to>-<id>/, manifest last;
#   switching   BULLSEYE_VERSION=<to> in .env, the earlier line kept as a comment; docker compose up bullseye;
#   gating      --update-check verify <to> <snapshot> until it passes or BULLSEYE_UPDATE_WAIT runs out (Docker's health is
#               not the gate: it stays healthy with the recorder away);
#   done        the earlier image removed by tag and digest (never a prune), then its own new image started;
#   rolling-back  stop; restore the backup over the data volume (owner and mode kept; a -wal or -shm beside a restored file
#               that is not in the backup removed); the recordings index moved aside when its schema changed; .env back to
#               <from>; start; the gate again: rolled-back, or failed when that fails too (then nothing more is touched).
# A refusal (refused) happens before anything stops: recording never pauses for it. An update stopped before the switch (the
# updater restarted, or the stop or the backup failed) ends interrupted: nothing changed, the earlier release runs again, the
# version is not a bad one and may be asked for again. rolled-back is only a switch undone. Each ended update is one line of
# history (with who asked); a request from the schedule for a version rolled back here is refused.
# Old backups: after a pass only, those of backups.ledger (its own list of the backups it made) beyond the newest
# BULLSEYE_UPDATE_KEEP are removed, never one of the running or previous version, nor of an update that ended interrupted or
# failed, nor anything the ledger does not name (see trim_backups). Bullseye cannot name a backup or a path to remove.
#
# Environment: BULLSEYE_IMAGE_REPO (the image repository, fixed by the compose file), COMPOSE_PROJECT_NAME (the project, the
# compose file's name), BULLSEYE_UPDATE_WAIT (seconds the gate waits, 300 to 1800, 300 unless set), BULLSEYE_UPDATE_KEEP (update
# backups kept, 1 to 10, 3 unless set), BULLSEYE_UPDATER_VERSION
# (its own version, set by its image). BULLSEYE_INSTALL_DIR, BULLSEYE_DATA_DIR and BULLSEYE_UPDATES_DIR are for its tests
# (deploy/updater/updater.test.sh); in the container the install folder is found from its own mount of it.
# Usage: bullseye-updater [--once]   (--once: one pass, for the tests)
set -uo pipefail

repo="Homosanians/bullseye"
# The first public release, v0.1.0: it and every release after it are signed. Kept equal to deploy/install.sh's (its test).
FIRST_SIGNED_VERSION=0.1.0
signer=(--certificate-oidc-issuer https://token.actions.githubusercontent.com
  --certificate-identity-regexp "^https://github\\.com/${repo//./\\.}/\\.github/workflows/publish\\.yml@refs/tags/v")
semver='(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(-[0-9A-Za-z-]+(\.[0-9A-Za-z-]+)*)?'
ulid='[0-9A-HJKMNP-TV-Z]{26}'
sha='sha256:[0-9a-f]{64}'
# The app's user in the Bullseye image, who owns its files and reads what the updater leaves for it in /updates.
app_uid=1654
poll=10
control=/app/control/Bullseye.Control.Host.dll
media=/app/media/Bullseye.Media.Host.dll
# /updates as the Bullseye container sees it, for the paths handed to its update gate.
shared=/updates

# The release tooling's SemVer comparison: beside this script in the image, deploy/release/ in the repository.
here="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
semver_newer="$here/semver-newer.sh"
[ -f "$semver_newer" ] || semver_newer="$here/../release/semver-newer.sh"
image_repo="${BULLSEYE_IMAGE_REPO:-ghcr.io/homosanians/bullseye}"
updater_repo="$image_repo-updater"
project="${COMPOSE_PROJECT_NAME:-bullseye}"
updates="${BULLSEYE_UPDATES_DIR:-/updates}"
data="${BULLSEYE_DATA_DIR:-/bullseye-data}"
install="${BULLSEYE_INSTALL_DIR:-}"
self_version="${BULLSEYE_UPDATER_VERSION:-0.0.0-dev}"
once=0

# The update in hand: the journal's fields.
variant="" id="" state="" from="" to="" digest="" updater_digest="null" index_from="null" index_to="null" from_image="" requested_by=""
verdict="" work=""
# Old update backups kept (BULLSEYE_UPDATE_KEEP, 1 to 10); the updater's own records of what ended and of the backups it made.
keep=3
history="$updates/history"
ledger="$updates/backups.ledger"

now() { date -u +%Y-%m-%dT%H:%M:%SZ; }
say() { printf '%s bullseye-updater: %s\n' "$(now)" "$*" >&2; }
die() { say "$*"; exit 1; }
json_text() { local s="${1//\\/\\\\}"; s="${s//\"/\\\"}"; printf '%s' "${s//[$'\001'-$'\037']/ }"; }
json_or_null() { if [ -n "$1" ]; then printf '"%s"' "$(json_text "$1")"; else printf 'null'; fi; }

# A file in a folder only the updater may change, written whole: a new temporary file (never an existing name), then renamed
# over the target, so a reader never sees half of it and a link planted at the name is replaced, not followed.
write_file() { # write_file <path> <mode> <content>
  local dir tmp
  dir="$(dirname -- "$1")"
  tmp="$(mktemp "$dir/.updater.XXXXXX")" || return 1
  if printf '%s\n' "$3" >"$tmp" && chmod "$2" "$tmp" && mv -f -- "$tmp" "$1"; then return 0; fi
  say "could not write $1"
  return 1
}

heartbeat() { write_file "$updates/updater.json" 644 "{\"version\":\"$(json_text "$self_version")\",\"at\":\"$(now)\"}" || true; }

status() { # status <state> <step> [error]
  write_file "$updates/status.json" 644 "{\"id\":$(json_or_null "$id"),\"state\":\"$1\",\"step\":\"$2\",\"from\":$(json_or_null "$from"),\"to\":$(json_or_null "$to"),\"error\":$(json_or_null "${3:-}"),\"requestedBy\":$(json_or_null "$requested_by"),\"at\":\"$(now)\"}" || true
  say "$1 ($2)${3:+: $3}"
}

journal() { # journal <state>: what a restart needs, in one line of a fixed shape (read_journal reads exactly this)
  state="$1"
  write_file "$updates/journal.json" 600 "{\"id\":\"$id\",\"state\":\"$state\",\"from\":\"$from\",\"to\":\"$to\",\"digest\":\"$digest\",\"updaterDigest\":$(json_or_null "${updater_digest#null}"),\"indexFrom\":$index_from,\"indexTo\":$index_to,\"fromImage\":\"$from_image\",\"requestedBy\":\"$requested_by\"}"
}

step() { # step <state> <step>: journal first, then status
  journal "$1" || { status failed "$2" "the journal could not be written; nothing more was done"; return 1; }
  status "$1" "$2"
}

finish() { # finish <state> <step> [error]: a terminal state, kept in the history too
  # The backup is held before the journal says how it ended: once the journal is ended, a restart resumes nothing, so a hold after
  # it could be lost to a crash (trim_at_start holds the journal's backup too, for a journal written by an earlier version).
  case "$1" in interrupted | failed) if [ -n "$id" ]; then hold_backup "$id"; fi ;; esac
  journal "$1" || true
  status "$1" "$2" "${3:-}"
  record_outcome "$1"
}

# A file of the updater's own in a folder the app may add to: a plain file, not a link, owned by the updater. Anything else at the
# name (the app could make it first) is not read.
own_file() { [ -f "$1" ] && [ ! -L "$1" ] && [ "$(stat -c %u "$1")" = "$(id -u)" ]; }

# The history: one line for each update that ended, the newest last: about 100, and every rolled-back and failed line. Bullseye reads it (the last automatic attempt, a
# version rolled back here); the updater refuses a schedule request for a version it rolled back, and keeps the backups of updates
# that ended interrupted or failed.
history_lines() {
  own_file "$history" || return 0
  head -c 1048576 -- "$history" | tr -d '\r' \
    | grep -E "^\\{\"id\":\"$ulid\",\"state\":\"(done|rolled-back|interrupted|failed|refused)\",\"from\":\"($semver)?\",\"to\":\"$semver\",\"requestedBy\":\"(schedule|[0-9a-f]{32})?\",\"at\":\"[0-9T:Z-]+\"\\}\$"
}

# One line more. The newest 99 other lines stay with it; a rolled-back or failed line is never dropped, so a version rolled back here
# is refused to the schedule (and skipped by Bullseye's) however many nights of refusals follow. Such lines come only from real
# rollbacks and failures, so they stay few.
record_outcome() { # record_outcome <state>
  [ -n "$id" ] || return 0
  local old
  old="$(history_lines | awk '
    { line[NR] = $0; lasting[NR] = ($0 ~ /"state":"(rolled-back|failed)",/); if (!lasting[NR]) others++ }
    END { seen = 0; for (i = 1; i <= NR; i++) { if (!lasting[i]) seen++; if (lasting[i] || others - seen < 99) print line[i] } }')"
  write_file "$history" 644 "${old:+$old
}{\"id\":\"$id\",\"state\":\"$1\",\"from\":\"$from\",\"to\":\"$to\",\"requestedBy\":\"$requested_by\",\"at\":\"$(now)\"}" || say "could not add to the history"
}

# An update that ended interrupted or failed holds its backup in the ledger itself ("held"): never removed by the updater, whatever
# the history says later. A failed update's backup is the admin's; an interrupted one's is kept as it was made.
hold_backup() { # hold_backup <id>
  own_file "$ledger" || return 0
  ledger_lines | grep -q "^$1 " || return 0
  ledger_set "$1" held || say "could not hold the backup of $1 in backups.ledger"
}

rolled_back_here() { # rolled_back_here <version>: an update to it ended rolled-back on this server
  history_lines | grep -F '"state":"rolled-back",' | grep -qF "\"to\":\"$1\","
}

refuse() { finish refused "$current_step" "$1"; return 1; }

# The journal, only when it is the updater's own: a plain file it owns, in exactly the shape journal writes.
read_journal() {
  local f="$updates/journal.json" line
  [ -f "$f" ] && [ ! -L "$f" ] || return 1
  [ "$(stat -c %u "$f")" = "$(id -u)" ] || { say "journal.json is not the updater's own; it is not acted on"; return 1; }
  line="$(head -c 2048 -- "$f" | tr -d '\r\n')"
  local states='resolving|verifying|stopping|backing-up|switching|gating|rolling-back|done|rolled-back|interrupted|failed|refused'
  local re="^\\{\"id\":\"($ulid)\",\"state\":\"($states)\",\"from\":\"($semver)?\",\"to\":\"($semver)\",\"digest\":\"($sha)?\",\"updaterDigest\":(\"$sha\"|null),\"indexFrom\":([0-9]{1,9}|null),\"indexTo\":([0-9]{1,9}|null),\"fromImage\":\"($sha)?\"(,\"requestedBy\":\"(schedule|[0-9a-f]{32})?\")?\\}$"
  [[ "$line" =~ $re ]] || { say "journal.json is not in the updater's shape; it is not acted on"; return 1; }
  id="${BASH_REMATCH[1]}" state="${BASH_REMATCH[2]}" from="${BASH_REMATCH[3]}" to="${BASH_REMATCH[9]}" digest="${BASH_REMATCH[15]}"
  updater_digest="${BASH_REMATCH[16]//\"/}" index_from="${BASH_REMATCH[17]}" index_to="${BASH_REMATCH[18]}" from_image="${BASH_REMATCH[19]}"
  requested_by="${BASH_REMATCH[21]}"
}

handled() { [ -f "$updates/handled" ] && grep -qxF -- "$1" "$updates/handled"; }
mark_handled() {
  local list=""
  if [ -f "$updates/handled" ] && [ ! -L "$updates/handled" ]; then list="$(cat -- "$updates/handled")"; fi
  write_file "$updates/handled" 644 "${list:+$list
}$1"
}

# --- Docker, only this project and these images -----------------------------------------------------------------------------

# Compose on the install's own file and .env, as this project: variables of this container never pick the image or profile.
compose() {
  (cd -- "$install" && env -u BULLSEYE_IMAGE -u BULLSEYE_VERSION -u BULLSEYE_VARIANT -u COMPOSE_FILE -u COMPOSE_PROFILES -u COMPOSE_PROJECT_NAME \
    -u COMPOSE_ENV_FILES -u COMPOSE_PATH_SEPARATOR \
    docker compose --project-directory "$install" --file "$install/docker-compose.yml" --project-name "$project" "$@")
}

container() { # the running bullseye container's id
  local cid
  cid="$(compose ps --quiet bullseye 2>/dev/null | head -n 1)"
  [[ "$cid" =~ ^[0-9a-f]{12,64}$ ]] || return 1
  printf '%s' "$cid"
}

gate_exec() { # gate_exec <cid> <args...>: the control host's --update-check, as the app's own user inside its container
  local cid="$1"; shift
  docker exec "$cid" dotnet "$control" --update-check "$@"
}

# Pulled by digest, checked to be that digest, tagged as the version compose names.
pull_digest() { # pull_digest <repository> <digest> <tag>
  docker pull --quiet "$1@$2" >/dev/null 2>&1 || return 1
  docker image inspect --format '{{range .RepoDigests}}{{println .}}{{end}}' "$1@$2" 2>/dev/null | tr -d '\r' | grep -qxF "$1@$2" || return 1
  docker tag "$1@$2" "$1:$3"
}

# --- The release --------------------------------------------------------------------------------------------------------------

# Whether a version must be signed: its X.Y.Z, the prerelease ignored, at or above FIRST_SIGNED_VERSION (the install script's).
signed_from() {
  local a b i
  IFS=. read -r -a a <<<"${1%%-*}"
  IFS=. read -r -a b <<<"$FIRST_SIGNED_VERSION"
  for i in 0 1 2; do
    if [ "$((10#${a[$i]}))" -ne "$((10#${b[$i]}))" ]; then [ "$((10#${a[$i]}))" -gt "$((10#${b[$i]}))" ]; return; fi
  done
}

fetch() { curl --fail --silent --show-error --location --proto '=https' --proto-redir '=https' --tlsv1.2 --retry 2 --max-time 120 --output "$2" "$1"; }

json_field() { # one string or number member of release.json, one key per line as the release job writes it
  local values
  values="$(sed -n "s/^[[:space:]]*\"$1\":[[:space:]]*\"\{0,1\}\([^\",]*\)\"\{0,1\},\{0,1\}[[:space:]]*\$/\1/p" "$2" | tr -d '\r')"
  [ "$(printf '%s' "$values" | grep -c '')" -eq 1 ] && printf '%s' "$values"
}

signed=0
fetch_release() { # into $work: SHA256SUMS, its signature when the release has one, and release.json, checked
  local base="https://github.com/$repo/releases/download/v$to" code lines
  signed=0
  fetch "$base/SHA256SUMS" "$work/SHA256SUMS" 2>/dev/null || { refuse "could not download SHA256SUMS of release $to (is it published?)"; return 1; }
  code="$(curl --silent --show-error --location --proto '=https' --proto-redir '=https' --tlsv1.2 --retry 2 --max-time 120 \
    --output "$work/SHA256SUMS.sigstore.json" --write-out '%{http_code}' "$base/SHA256SUMS.sigstore.json" 2>/dev/null)" || code=failed
  if signed_from "$to"; then
    [ "$code" = 200 ] || { refuse "release $to must be signed (every release from $FIRST_SIGNED_VERSION on is), and its signature SHA256SUMS.sigstore.json could not be fetched (answer: $code)"; return 1; }
  elif [ "$code" = 404 ]; then
    say "release $to is not signed (published while the repository was private): its files are checked against SHA256SUMS alone"
  else
    [ "$code" = 200 ] || { refuse "the signature of release $to could not be fetched (answer: $code)"; return 1; }
  fi
  if [ "$code" = 200 ]; then
    cosign verify-blob --bundle "$work/SHA256SUMS.sigstore.json" "${signer[@]}" "$work/SHA256SUMS" >/dev/null 2>&1 \
      || { refuse "the signature of release $to's SHA256SUMS did not verify: its files are not the ones the release workflow published"; return 1; }
    signed=1
  fi
  fetch "$base/release.json" "$work/release.json" 2>/dev/null || { refuse "could not download release.json of release $to"; return 1; }
  lines="$(tr -d '\r' <"$work/SHA256SUMS" | awk '$1 ~ /^[0-9a-f]{64}$/ && ($2 == "release.json" || $2 == "*release.json")')"
  [ "$(printf '%s' "$lines" | grep -c '')" -eq 1 ] || { refuse "SHA256SUMS of release $to has no single line for release.json"; return 1; }
  (cd "$work" && printf '%s\n' "$lines" | sha256sum -c - >/dev/null 2>&1) \
    || { refuse "release.json of release $to does not match its checksum in SHA256SUMS"; return 1; }
}

check_release() { # release.json is the target, of this repository, and one the updater may take
  local f="$work/release.json" got
  got="$(json_field version "$f")" || got=""
  [ "$got" = "$to" ] || { refuse "release.json is for '$got', not $to"; return 1; }
  got="$(json_field image "$f")" || got=""
  [ "$got" = "$image_repo" ] || { refuse "release.json names the image '$got', not $image_repo: the updater installs only its own repository's"; return 1; }
  digest="$(json_field digest "$f")" || digest=""
  [[ "$digest" =~ ^$sha$ ]] || { digest=""; refuse "release.json has no image digest"; return 1; }
  # A GPU install takes the release's image of its kind, never the CPU image in its place.
  if [ -n "$variant" ]; then
    digest="$(json_field "${variant}Digest" "$f")" || digest=""
    [[ "$digest" =~ ^$sha$ ]] || { digest=""; refuse "release $to has no -$variant image (BULLSEYE_VARIANT=$variant in .env): update by hand"; return 1; }
  fi
  updater_digest="$(json_field updaterDigest "$f")" || updater_digest=""
  [[ "$updater_digest" =~ ^($sha|null)$ ]] || { updater_digest=null; refuse "release.json's updaterDigest is neither a digest nor null"; return 1; }
  got="$(json_field breaking "$f")" || got=""
  [ "$got" = false ] || { refuse "release $to is breaking: update by hand, following its Upgrade notes and the steps under Update by hand on the Updating page (docs/src/content/docs/updating.md#update-by-hand)"; return 1; }
  got="$(sed -n 's/^[[:space:]]*"schemas":.*"index":[[:space:]]*\([0-9]\{1,9\}\)[^0-9].*$/\1/p' "$f" | head -n 1)"
  index_to="${got:-null}"
}

# --- The install --------------------------------------------------------------------------------------------------------------

read_env() { # from: the one BULLSEYE_VERSION line of .env, and the GPU image (BULLSEYE_VARIANT) if any; an image of the user's own (BULLSEYE_IMAGE) is not the updater's
  local f="$install/.env" lines
  lines="$(tr -d '\r' <"$f" | grep -E '^BULLSEYE_VERSION=' || true)"
  [ "$(printf '%s' "$lines" | grep -c '')" -eq 1 ] || { refuse ".env must have one BULLSEYE_VERSION line"; return 1; }
  from="${lines#BULLSEYE_VERSION=}"
  [[ "$from" =~ ^$semver$ ]] || { local v="$from"; from=""; refuse ".env's BULLSEYE_VERSION '$v' is not a release version (X.Y.Z)"; return 1; }
  if tr -d '\r' <"$f" | grep -qE '^BULLSEYE_IMAGE=.+'; then
    refuse ".env sets BULLSEYE_IMAGE, an image of your own: the updater changes only BULLSEYE_VERSION; update by hand"; return 1
  fi
  lines="$(tr -d '\r' <"$f" | grep -E '^BULLSEYE_VARIANT=' || true)"
  [ "$(printf '%s' "$lines" | grep -c '')" -le 1 ] || { refuse ".env has more than one BULLSEYE_VARIANT line"; return 1; }
  variant="${lines#BULLSEYE_VARIANT=}"
  [[ "$variant" =~ ^(|openvino|cuda)$ ]] || { local v="$variant"; variant=""; refuse ".env's BULLSEYE_VARIANT '$v' is not openvino or cuda"; return 1; }
}

set_env_version() { # set_env_version <version> <why>: the earlier line kept as a comment, written whole, owner and mode kept
  local f="$install/.env" tmp om old
  old="$(tr -d '\r' <"$f" | sed -n 's/^BULLSEYE_VERSION=//p' | head -n 1)"
  [ "$old" != "$1" ] || return 0
  om="$(stat -c '%u:%g:%a' "$f")" || return 1
  tmp="$(mktemp "$install/.env.updater.XXXXXX")" || return 1
  tr -d '\r' <"$f" | awk -v v="$1" -v note="# Updater, $2 ($(now)): BULLSEYE_VERSION=$old" '
    /^# Updater, / { next }
    /^BULLSEYE_VERSION=/ { print note; print "BULLSEYE_VERSION=" v; next }
    { print }' >"$tmp" || return 1
  chown "${om%:*}" "$tmp" && chmod "${om##*:}" "$tmp" && mv -f -- "$tmp" "$f"
}

# --- Backup and restore -------------------------------------------------------------------------------------------------------

backup_path() { printf '%s' "$data/backups/update-$from-to-$to-$id"; }

backup() {
  local b entry name list p size sum om tmp lines="" first=1
  [ ! -L "$data/backups" ] || { say "$data/backups is a link"; return 1; }
  if [ ! -d "$data/backups" ]; then mkdir -- "$data/backups" && chown "$(id -u):$(id -g)" "$data/backups" && chmod 700 "$data/backups" || return 1; fi
  b="$(backup_path)"
  [ ! -e "$b" ] && [ ! -L "$b" ] || { say "$b exists already"; return 1; }
  mkdir -- "$b" "$b/data" && chmod 700 "$b" || return 1
  for entry in "$data"/* "$data"/.[!.]* "$data"/..?*; do
    [ -e "$entry" ] || [ -L "$entry" ] || continue
    name="${entry##*/}"
    case "$name" in models | backups | run) continue ;; esac
    cp -a -- "$entry" "$b/data/" || { say "could not copy $name"; return 1; }
  done
  list="$(cd "$b/data" && find . -type f | sed 's|^\./||' | LC_ALL=C sort)" || return 1
  while IFS= read -r p; do
    [ -n "$p" ] || continue
    [[ "$p" != *[\"\\]* && "$p" != *[$'\001'-$'\037']* ]] || { say "a file name the manifest cannot hold: $p"; return 1; }
    size="$(wc -c <"$b/data/$p" | tr -d ' ')" && sum="$(sha256sum <"$b/data/$p" | cut -d' ' -f1)" && om="$(stat -c '%u:%g:%a' "$data/$p")" || return 1
    if [ "$first" -eq 0 ]; then lines+=","$'\n'; fi
    first=0
    lines+="    {\"path\":\"$p\",\"size\":$size,\"sha256\":\"$sum\",\"owner\":\"${om%:*}\",\"mode\":\"${om##*:}\"}"
  done <<<"$list"
  # The manifest last: a backup without one is incomplete, and is neither restored nor counted as the updater's.
  tmp="$(mktemp "$b/.manifest.XXXXXX")" || return 1
  printf '{\n  "from": "%s",\n  "to": "%s",\n  "id": "%s",\n  "made": "%s",\n  "files": [\n%s\n  ]\n}\n' "$from" "$to" "$id" "$(now)" "$lines" >"$tmp" \
    && chmod 600 "$tmp" && mv -f -- "$tmp" "$b/manifest.json" || return 1
  # Then the ledger: only a backup it names may ever be removed. One that never joins it is kept.
  ledger_add || say "could not add the backup to backups.ledger; it is kept until removed by hand"
}

# --- Old backups: the ledger --------------------------------------------------------------------------------------------------
# backups.ledger, the updater's own, one line per backup it made: "<id> <from> <to> kept", or "pruning" while it is removed. Old
# backups are removed by this ledger alone, never by a look at the names in /data/backups: a folder it does not name is never
# touched, nor anything outside /data/backups.

ledger_lines() { # the ledger's well-formed lines, or nothing when it is not the updater's own
  own_file "$ledger" || return 0
  head -c 262144 -- "$ledger" | tr -d '\r' | grep -E "^$ulid $semver $semver (kept|held|pruning)\$" || true
}

ledger_write() { write_file "$ledger" 600 "$1"; }

ledger_add() {
  local lines
  lines="$(ledger_lines)"
  ledger_write "${lines:+$lines
}$id $from $to kept"
}

ledger_set() { # ledger_set <id> <state>
  ledger_write "$(ledger_lines | awk -v id="$1" -v s="$2" '$1 == id { $4 = s } { print }')"
}

ledger_drop() { # ledger_drop <id>
  ledger_write "$(ledger_lines | awk -v id="$1" '$1 != id')"
}

manifest_is() { # manifest_is <file> <id> <from> <to>: the manifest backup() wrote for that backup
  [ -f "$1" ] && [ ! -L "$1" ] && grep -qxF "  \"id\": \"$2\"," "$1" && grep -qxF "  \"from\": \"$3\"," "$1" && grep -qxF "  \"to\": \"$4\"," "$1"
}

# One old backup of the ledger: marked in the ledger, renamed aside to .pruning-<id> (so a half-removed folder never looks like a
# backup), removed, then taken out of the ledger. Each step may be cut short; the next start finishes it from the mark. All inside
# /data/backups, by relative names: a folder or link swapped in for it is never followed.
retire() { # retire <id> <from> <to>
  local rid="$1" name="update-$2-to-$3-$1" rc
  ledger_set "$rid" pruning || return 1
  (
    cd -P -- "$data/backups" 2>/dev/null || exit 1
    [ "$(pwd -P)" = "$(cd -P -- "$data" && pwd -P)/backups" ] || exit 1
    if [ -e "$name" ] || [ -L "$name" ]; then
      if [ -L "$name" ] || [ ! -d "$name" ] || [ "$(stat -c %u -- "$name")" != "$(id -u)" ] || ! manifest_is "$name/manifest.json" "$rid" "$2" "$3"; then
        say "backups/$name is not the backup the ledger names; it is kept"
        exit 3
      fi
      if [ -e ".pruning-$rid" ] || [ -L ".pruning-$rid" ]; then say "backups/.pruning-$rid exists already; backups/$name is kept"; exit 1; fi
      mv -- "$name" ".pruning-$rid" || exit 1
    fi
    if [ -e ".pruning-$rid" ] || [ -L ".pruning-$rid" ]; then
      if [ -L ".pruning-$rid" ] || [ ! -d ".pruning-$rid" ] || [ "$(stat -c %u -- ".pruning-$rid")" != "$(id -u)" ]; then
        say "backups/.pruning-$rid is not the updater's; it is kept"
        exit 1
      fi
      rm -r -- ".pruning-$rid" || exit 1
    fi
  )
  rc=$?
  case "$rc" in
    0) ledger_drop "$rid" && say "removed the old backup $name" ;;
    3) ledger_drop "$rid" ;;
    *) say "could not remove the old backup $name; it is tried again at the next start" ;;
  esac
}

# After a pass (and at a start that follows one): every backup of the ledger beyond the newest $keep is removed, except those of
# the running or the previous version and those of an update that ended interrupted or failed. A removal cut short is finished first.
trim_backups() { # trim_backups <running> <previous> <select: 1 after a pass, 0 to only finish marked removals>
  local running="$1" previous="$2" select="$3" rid rfrom rto rstate kept guarded n i=0
  if [ -e "$ledger" ] || [ -L "$ledger" ]; then
    own_file "$ledger" || { say "backups.ledger is not the updater's own; no backup is removed"; return 0; }
  fi
  [ -d "$data/backups" ] && [ ! -L "$data/backups" ] && [ "$(stat -c %u "$data/backups")" = "$(id -u)" ] || return 0
  # Belt and braces beside "held": the history's interrupted and failed ids.
  guarded="$(history_lines | sed -nE 's/^\{"id":"([0-9A-Z]+)","state":"(interrupted|failed)",.*/\1/p')"
  # A removal marked but cut short. Once renamed aside it is finished; still under its own name, it is checked against the guards
  # again (the version that runs may have changed since the mark) and goes back to kept when one holds.
  while read -r rid rfrom rto rstate; do
    [ "$rstate" = pruning ] || continue
    if [ -d "$data/backups/update-$rfrom-to-$rto-$rid" ] && is_guarded "$rid" "$rfrom" "$rto"; then
      ledger_set "$rid" kept || true
      say "the removal of backups/update-$rfrom-to-$rto-$rid was not begun and the backup is guarded now; it is kept"
      continue
    fi
    retire "$rid" "$rfrom" "$rto"
  done <<<"$(ledger_lines)"
  [ "$select" = 1 ] && [ -n "$running" ] || return 0
  kept="$(ledger_lines | awk '$4 == "kept"')"
  [ -n "$kept" ] || return 0
  n="$(grep -c '' <<<"$kept")"
  while read -r rid rfrom rto rstate; do
    i=$((i + 1))
    if ((n - i < keep)); then continue; fi
    if is_guarded "$rid" "$rfrom" "$rto"; then continue; fi
    retire "$rid" "$rfrom" "$rto"
  done <<<"$kept"
}

# Never removed: a backup made from the running or the previous version, or to the running one, or of an update that ended interrupted
# or failed. Uses trim_backups' running, previous and guarded.
is_guarded() { # is_guarded <id> <from> <to>
  { [ -n "$running" ] && { [ "$2" = "$running" ] || [ "$3" = "$running" ]; }; } \
    || { [ -n "$previous" ] && [ "$2" = "$previous" ]; } \
    || grep -qxF -- "$1" <<<"$guarded"
}

# At start: finish a removal a restart cut short (the guards checked against the version .env names); and when the last update passed,
# remove what that pass would have.
trim_at_start() {
  local running previous
  running="$(tr -d '\r' <"$install/.env" 2>/dev/null | sed -n 's/^BULLSEYE_VERSION=//p' | head -n 1)"
  [[ "$running" =~ ^$semver$ ]] || running=""
  # A journal that ended interrupted or failed holds its backup, whatever a crash cut short before (hold_backup is idempotent).
  local ended
  ended="$( (read_journal 2>/dev/null && case "$state" in interrupted | failed) printf '%s' "$id" ;; esac) || true)"
  if [[ "$ended" =~ ^$ulid$ ]]; then hold_backup "$ended"; fi
  previous="$( (read_journal 2>/dev/null && [ "$state" = done ] && [ "$to" = "$running" ] && printf 'ok %s' "$from") || true)"
  if [ "${previous%% *}" = ok ]; then trim_backups "$running" "${previous#ok }" 1; else trim_backups "$running" "" 0; fi
}

manifest_entries() { # path<TAB>sha256<TAB>owner<TAB>mode, one per file of the backup's manifest
  local t=$'\t'
  sed -n "s/^[[:space:]]*{\"path\":\"\\([^\"]*\\)\",\"size\":[0-9]*,\"sha256\":\"\\([0-9a-f]\\{64\\}\\)\",\"owner\":\"\\([0-9]*:[0-9]*\\)\",\"mode\":\"\\([0-7]\\{3,4\\}\\)\"},\\{0,1\\}\$/\\1$t\\2$t\\3$t\\4/p" "$1"
}

in_manifest() { cut -f1 <<<"$2" | grep -qxF -- "$1"; }

# A link where a restored path or one of its folders should be was put there after the backup (Bullseye was stopped since):
# removed, so the copy never writes through it to somewhere else.
unlink_on_path() { # unlink_on_path <relative path>
  local part="" seg segs
  IFS=/ read -r -a segs <<<"$1"
  for seg in "${segs[@]}"; do
    part="${part:+$part/}$seg"
    if [ -L "$data/$part" ]; then rm -f -- "$data/$part" || return 1; fi
  done
}

restore() {
  local b entries p sum owner mode s
  b="$(backup_path)"
  [ -d "$b/data" ] && [ ! -L "$b" ] && [ -f "$b/manifest.json" ] || { say "the backup $b is not there or not complete"; return 1; }
  entries="$(manifest_entries "$b/manifest.json")"
  [ -n "$entries" ] || { say "the backup's manifest lists no files"; return 1; }
  # Every file as the manifest says, before anything is touched.
  while IFS=$'\t' read -r p sum owner mode; do
    [ "$(sha256sum <"$b/data/$p" 2>/dev/null | cut -d' ' -f1)" = "$sum" ] || { say "the backup's $p does not match its manifest"; return 1; }
  done <<<"$entries"
  while IFS=$'\t' read -r p sum owner mode; do
    unlink_on_path "$p" || return 1
    # SQLite would replay the newer release's log onto the restored file: a -wal or -shm the backup does not have goes.
    for s in -wal -shm; do
      if { [ -e "$data/$p$s" ] || [ -L "$data/$p$s" ]; } && ! in_manifest "$p$s" "$entries"; then rm -f -- "$data/$p$s" || return 1; fi
    done
  done <<<"$entries"
  cp -a -- "$b/data/." "$data/" || return 1
  while IFS=$'\t' read -r p sum owner mode; do
    chown "$owner" "$data/$p" && chmod "$mode" "$data/$p" || return 1
  done <<<"$entries"
}

# The recordings index, on the recordings volume the updater does not mount: moved aside by the earlier release's own image
# and user, with the service's own mounts, so that it is made again from the files. Never deleted.
move_index_aside() {
  compose run --rm --no-deps --entrypoint sh bullseye -c \
    'cd "${BULLSEYE_RECORDINGS:-/recordings}" && for f in index.sqlite index.sqlite-wal index.sqlite-shm; do if [ -e "$f" ]; then mv -n -- "$f" "$f.from-$1"; fi; done' \
    sh "$to-$id" >/dev/null
}

# --- The gate -----------------------------------------------------------------------------------------------------------------

gate() { # gate <version>: --update-check verify until it passes or the wait runs out
  local tries=$((wait_s / poll)) i cid
  verdict=""
  for ((i = 0; i < tries; i++)); do
    heartbeat
    if cid="$(container)"; then
      if verdict="$(gate_exec "$cid" verify "$1" "$shared/snapshot-$id.json" 2>/dev/null | head -c 4096)"; then return 0; fi
    fi
    sleep "$poll"
  done
  return 1
}

# --- The flow -----------------------------------------------------------------------------------------------------------------

current_step=request
update() {
  local cid rc snap facts reason
  work="$(mktemp -d)" || { finish failed release "no temporary folder"; return 1; }
  current_step=release; step resolving release || return 1
  read_env || return 1
  [ "$to" != "$from" ] || { refuse "Bullseye $to runs already"; return 1; }
  # Never older: whatever the app's update check says, and so never an older updater image through the self-update either.
  rc=0; bash "$semver_newer" "$to" "$from" >/dev/null 2>&1 || rc=$?
  case "$rc" in
    0) ;;
    1) refuse "release $to is older than the running $from (downgrade): going back is done by hand (the Updating page)"; return 1 ;;
    *) refuse "release $to cannot be compared with the running $from"; return 1 ;;
  esac
  fetch_release || return 1
  check_release || return 1
  cid="$(container)" || { refuse "Bullseye is not running: start it, then ask again"; return 1; }
  write_file "$updates/release-$id.json" 644 "$(cat "$work/release.json")" || { refuse "could not hand release.json to the update check"; return 1; }
  current_step=preflight; step resolving preflight || return 1
  gate_exec "$cid" preflight "$shared/release-$id.json" 2>/dev/null | head -c 65536 >"$work/preflight"; rc=${PIPESTATUS[0]}
  case "$rc" in
    0) ;;
    3) refuse "refused by the update check (schema): the database is newer than release $to knows"; return 1 ;;
    4) refuse "refused by the update check (min-upgrade-from): update to the release its notes name first"; return 1 ;;
    5) refuse "refused by the update check (compose): release $to has another compose contract; follow its Upgrade notes by hand"; return 1 ;;
    6) refuse "refused by the update check (ai-contract): update the separate AI service first, or check that it is reachable"; return 1 ;;
    7) refuse "refused by the update check (downgrade): going back is done by hand"; return 1 ;;
    8) refuse "refused by the update check (space): the data volume needs twice the backup's size free"; return 1 ;;
    *) refuse "the update check did not answer (exit $rc)"; return 1 ;;
  esac

  current_step=signature; step verifying signature || return 1
  if [ "$signed" -eq 1 ]; then
    cosign verify "${signer[@]}" "$image_repo@$digest" >/dev/null 2>&1 \
      || { refuse "the image's signature did not verify ($image_repo@$digest): it is not the release workflow's"; return 1; }
    if [ "$updater_digest" != null ]; then
      cosign verify "${signer[@]}" "$updater_repo@$updater_digest" >/dev/null 2>&1 \
        || { refuse "the updater image's signature did not verify ($updater_repo@$updater_digest)"; return 1; }
    fi
  fi
  current_step=pull; step verifying pull || return 1
  pull_digest "$image_repo" "$digest" "$to${variant:+-$variant}" || { refuse "could not pull $image_repo@$digest, or it is not the release's digest"; return 1; }
  if [ "$updater_digest" != null ]; then
    pull_digest "$updater_repo" "$updater_digest" "$to" || { refuse "could not pull $updater_repo@$updater_digest, or it is not the release's digest"; return 1; }
  fi
  current_step=snapshot; step verifying snapshot || return 1
  snap="$(gate_exec "$cid" snapshot 2>/dev/null | head -c 65536)" && [[ "$snap" == "{"*"}" ]] || { refuse "the update check's snapshot did not answer"; return 1; }
  write_file "$updates/snapshot-$id.json" 644 "$snap" || { refuse "could not keep the snapshot"; return 1; }
  # The volume the backup copies must be Bullseye's own /data (a host path or another project's volume would back up nothing
  # real): the update token Bullseye writes at each start, read inside its container and here, must be the same.
  local token_there token_here
  token_there="$(docker exec "$cid" cat /data/run/update-token 2>/dev/null | head -c 4096)" || token_there=""
  token_here=""
  if [ -f "$data/run/update-token" ] && [ ! -L "$data/run/update-token" ]; then
    token_here="$(timeout 5 head -c 4096 -- "$data/run/update-token" 2>/dev/null)" || token_here=""
  fi
  [ -n "$token_here" ] && [ "$token_here" = "$token_there" ] \
    || { refuse "the updater's data volume is not Bullseye's /data: mount the same volume (data:/bullseye-data)"; return 1; }
  facts="$(docker exec "$cid" dotnet "$media" --release-facts 2>/dev/null | head -c 256 | tr -d '\r')"
  if [[ "$facts" =~ ^\{\"index\":([0-9]{1,9})\}$ ]]; then index_from="${BASH_REMATCH[1]}"; else index_from=null; fi
  from_image="$(docker inspect --format '{{.Image}}' "$cid" 2>/dev/null | head -c 256 | tr -d '\r')"
  [[ "$from_image" =~ ^$sha$ ]] || from_image=""

  current_step=stop; step stopping stop || return 1
  compose stop bullseye >/dev/null || { start_unchanged "could not stop Bullseye"; return 1; }
  current_step=backup; step backing-up backup || return 1
  backup || { start_unchanged "the backup failed; nothing was changed"; return 1; }
  current_step=switch; step switching switch || return 1
  set_env_version "$to" "before the update to $to" || { start_unchanged "could not write .env; nothing was changed"; return 1; }
  compose up --detach --no-deps --pull never bullseye >/dev/null || { rollback "Bullseye $to did not start"; return 1; }
  switched
}

# After the switch: the new release's gate decides.
switched() {
  current_step=gate; step gating gate || return 1
  if gate "$to"; then passed; else rollback "Bullseye $to did not pass the update check in ${wait_s} s: ${verdict:-no answer}"; fi
}

passed() {
  finish done done
  remove_old_image
  # Only after a pass: a rollback, a refusal or a failure keeps every backup.
  trim_backups "$to" "$from" 1
  self_update
}

# Stopped, nothing changed (no switch yet): the release that ran starts again and must pass its gate.
start_unchanged() { # start_unchanged <why>
  current_step=start
  set_env_version "$from" "back to $from" || true
  if compose up --detach --no-deps --pull never bullseye >/dev/null && gate "$from"; then
    finish interrupted start "$1; Bullseye $from runs again, and $to may be asked for again"
  else
    finish failed start "$1; and Bullseye $from did not pass the update check either: nothing more was done"
  fi
}

rollback() { # rollback <why>
  local why="$1"
  current_step=stop; step rolling-back stop || return 1
  compose stop bullseye >/dev/null || { finish failed stop "$why; and Bullseye could not be stopped to roll back: nothing more was done"; return 1; }
  current_step=restore; step rolling-back restore || return 1
  restore || { finish failed restore "$why; and the backup could not be restored: nothing more was done (the backup is in $(backup_path))"; return 1; }
  current_step=switch; step rolling-back switch || return 1
  set_env_version "$from" "rolled back from $to" || { finish failed switch "$why; and .env could not be set back to $from"; return 1; }
  if [ "$index_from" = null ] || [ "$index_to" = null ] || [ "$index_from" != "$index_to" ]; then
    current_step=index; step rolling-back index || return 1
    move_index_aside || { finish failed index "$why; and the recordings index could not be moved aside"; return 1; }
  fi
  current_step=start; step rolling-back start || return 1
  if compose up --detach --no-deps --pull never bullseye >/dev/null && gate "$from"; then
    finish rolled-back start "$why"
  else
    finish failed start "$why; and Bullseye $from did not pass the update check after the rollback: nothing more was done (the backup is in $(backup_path))"
  fi
}

# The earlier image, once the new release passed: only when its one tag is the earlier version of this repository, by that tag
# and its digests, never forced (an image a container still uses stays), never a prune.
remove_old_image() {
  local tags refs=() d
  [ -n "$from_image" ] || return 0
  tags="$(docker image inspect --format '{{range .RepoTags}}{{println .}}{{end}}' "$from_image" 2>/dev/null | tr -d '\r' | sed '/^$/d')" || return 0
  [ "$tags" = "$image_repo:$from${variant:+-$variant}" ] || { say "the earlier image is kept: it has other tags"; return 0; }
  refs+=("$image_repo:$from${variant:+-$variant}")
  while IFS= read -r d; do
    if [[ "$d" =~ ^${image_repo//./\\.}@$sha$ ]]; then refs+=("$d"); fi
  done < <(docker image inspect --format '{{range .RepoDigests}}{{println .}}{{end}}' "$from_image" 2>/dev/null | tr -d '\r')
  docker image rm "${refs[@]}" >/dev/null 2>&1 || say "the earlier image is kept: Docker did not remove it"
}

# Last: the updater replaces itself with the release's updater image, already pulled and checked by digest. Compose cannot
# recreate the container it runs in, so a short-lived copy of the new image does it, with the socket and the install folder.
self_update() {
  [ "$updater_digest" != null ] || return 0
  local opts=(--detach --rm --name "$project-updater-handoff" --network none --security-opt no-new-privileges:true
    --volume /var/run/docker.sock:/var/run/docker.sock --volume "$install:$install" --entrypoint docker)
  docker run "${opts[@]}" "$updater_repo@$updater_digest" \
    compose --project-directory "$install" --file "$install/docker-compose.yml" --project-name "$project" \
    up --detach --no-deps --pull never bullseye-updater >/dev/null 2>&1 || say "could not start the new updater; this one keeps running"
}

# A restart mid-update: the journal says where it stopped.
resume() {
  read_journal || return 0
  case "$state" in done | rolled-back | interrupted | failed | refused) return 0 ;; esac
  say "resuming the update $id ($from to $to), stopped while $state"
  # The GPU image's suffix, for the earlier image's tag once the update passes; anything unexpected keeps that image.
  variant="$(tr -d '\r' <"$install/.env" 2>/dev/null | sed -n 's/^BULLSEYE_VARIANT=//p' | head -n 1)" || variant=""
  [[ "$variant" =~ ^(|openvino|cuda)$ ]] || variant=""
  case "$state" in
    resolving | verifying) current_step=resume; finish interrupted resume "the updater was stopped before anything stopped; nothing was changed, and $to may be asked for again" ;;
    stopping | backing-up) start_unchanged "the updater was stopped before the switch; nothing was changed" ;;
    switching | gating)
      local cur
      cur="$(tr -d '\r' <"$install/.env" | sed -n 's/^BULLSEYE_VERSION=//p' | head -n 1)"
      # .env still naming the earlier release: the switch never happened and nothing changed since the backup.
      if [ "$cur" = "$from" ]; then start_unchanged "the updater was stopped before .env named $to; nothing was changed"
      elif [ "$cur" = "$to" ] && compose up --detach --no-deps --pull never bullseye >/dev/null; then switched
      else rollback "the updater was stopped during the switch"; fi ;;
    rolling-back) rollback "the updater was stopped while rolling back" ;;
  esac
}

# The request: a version and nothing else, or it is refused unread beyond its shape. It is first renamed into a fresh folder
# only the updater may change, so the app can no longer swap or relink what is checked; there it must be a plain file with one
# name (not a link, a FIFO or a hard link to something else), and it is read once, at most 1025 bytes.
take_request() {
  local f="$updates/request.json" taken raw body why="" n
  [ -e "$f" ] || [ -L "$f" ] || return 0
  taken="$(mktemp -d "$updates/.request.XXXXXX")" || { say "could not take request.json"; return 0; }
  chmod 700 "$taken"
  if ! mv -- "$f" "$taken/request.json" 2>/dev/null; then rmdir -- "$taken" 2>/dev/null; return 0; fi
  if [ -L "$taken/request.json" ] || [ ! -f "$taken/request.json" ]; then why="request.json is not a plain file"
  elif [ "$(stat -c %h "$taken/request.json")" != 1 ]; then why="request.json has other names (a hard link)"
  else
    raw="$(head -c 1025 -- "$taken/request.json" 2>/dev/null; printf x)"
    raw="${raw%x}"
    n="$(LC_ALL=C; printf '%s' "${#raw}")"
    if [ "$n" -gt 1024 ]; then why="request.json is larger than a request"; fi
  fi
  rm -f -- "$taken/request.json"
  rmdir -- "$taken" 2>/dev/null
  [ -z "$why" ] || { bad_request "$why"; return 0; }
  body="$(tr '\r\n\t' '   ' <<<"$raw")"
  local w='[[:space:]]*'
  local at='[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(\.[0-9]{1,9})?(Z|[+-][0-9]{2}:[0-9]{2})'
  local re="^$w\\{$w\"id\"$w:$w\"($ulid)\"$w,$w\"target\"$w:$w\"($semver)\"$w,$w\"requestedBy\"$w:$w\"(schedule|[0123456789abcdef]{32})\"$w,$w\"at\"$w:$w\"$at\"$w\\}$w\$"
  [[ "$body" =~ $re ]] || { bad_request "request.json is not a request for a version ({\"id\", \"target\", \"requestedBy\", \"at\"} and nothing else)"; return 0; }
  local rid="${BASH_REMATCH[1]}" target="${BASH_REMATCH[2]}" by="${BASH_REMATCH[8]}"
  handled "$rid" && return 0
  # Handled before it runs: a restart never starts the same request again; the journal finishes it instead.
  mark_handled "$rid" || { say "could not record the request as handled; not acting on it"; return 0; }
  id="$rid" to="$target" from="" digest="" updater_digest=null index_from=null index_to=null from_image="" requested_by="$by"
  say "request $id: update to $to${by:+, asked by ${by/#schedule/the schedule}}"
  # The schedule never installs a version rolled back here (the app does not ask; this is the second lock). An admin may.
  if [ "$by" = schedule ] && rolled_back_here "$to"; then
    current_step=request
    finish refused request "release $to was rolled back on this server before: automatic updates never install it again (an admin may still ask for it)"
    return 0
  fi
  update || true
  if [ -n "${work:-}" ]; then rm -f -- "$work"/* 2>/dev/null; rmdir -- "$work" 2>/dev/null; work=""; fi
}

bad_request() { # bad_request <why>: the request was taken away, so it is said once
  id="" from="" to="" requested_by=""
  current_step=request
  status refused request "$1"
}

# The updates folder the updater's own: Bullseye's group may add a request to it, the sticky bit keeps it from replacing or
# removing what the updater wrote there.
prepare_updates() {
  [ -d "$updates" ] && [ ! -L "$updates" ] || die "$updates is not a folder (mount the updates volume)"
  chown "$(id -u):$app_uid" "$updates" && chmod 1775 "$updates" || die "could not take $updates"
}

# The install folder at its host path: compose resolves the compose file's relative paths (./certs) against it, and the
# daemon reads them on the host. The service mounts it at /install; the updater links its host path there.
find_install() {
  if [ -z "$install" ]; then
    local self host
    self="$(docker ps --quiet --no-trunc --filter "label=com.docker.compose.project=$project" --filter "label=com.docker.compose.service=bullseye-updater" | head -n 1)"
    [ -n "$self" ] || die "cannot find this updater's own container in the project $project"
    host="$(docker inspect --format '{{range .Mounts}}{{if eq .Destination "/install"}}{{.Source}}{{end}}{{end}}' "$self" | tr -d '\r')"
    [[ "$host" == /?* && "$host" != *$'\n'* && "/$host/" != */../* && "/$host/" != */./* ]] || die "the install folder is not mounted at /install"
    if [ "$host" != /install ]; then
      if [ -e "$host" ] && [ ! -L "$host" ]; then die "$host exists in the updater's image; cannot link the install folder there"; fi
      mkdir -p -- "$(dirname -- "$host")" && ln -sfn /install "$host" || die "could not link $host to /install"
    fi
    install="$host"
  fi
  [ -f "$install/docker-compose.yml" ] && [ -f "$install/.env" ] || die "$install has no docker-compose.yml and .env: mount the install folder (.:/install)"
}

main() {
  case "${1:-}" in
    --once) once=1 ;;
    "") ;;
    *) die "usage: bullseye-updater [--once]" ;;
  esac
  [[ "$project" =~ ^[a-z0-9][a-z0-9_-]*$ ]] || die "COMPOSE_PROJECT_NAME '$project' is not a project name"
  [[ "$image_repo" =~ ^[a-z0-9]+([._-][a-z0-9]+)*(\.[a-z0-9]+)*(:[0-9]+)?(/[a-z0-9]+([._-][a-z0-9]+)*)+$ ]] || die "BULLSEYE_IMAGE_REPO '$image_repo' is not an image repository"
  wait_s="${BULLSEYE_UPDATE_WAIT:-300}"
  [[ "$wait_s" =~ ^[0-9]+$ ]] || die "BULLSEYE_UPDATE_WAIT must be a number of seconds"
  wait_s=$((10#$wait_s))
  ((wait_s >= 300)) || wait_s=300
  ((wait_s <= 1800)) || wait_s=1800
  keep="${BULLSEYE_UPDATE_KEEP:-3}"
  [[ "$keep" =~ ^[0-9]{1,6}$ ]] || die "BULLSEYE_UPDATE_KEEP must be a number of backups"
  keep=$((10#$keep))
  ((keep >= 1)) || keep=1
  ((keep <= 10)) || keep=10
  [ -f "$semver_newer" ] || die "semver-newer.sh is not beside the updater"
  prepare_updates
  find_install
  say "version $self_version, project $project, install $install; checking $updates every $poll s; keeping $keep update backups"
  trim_at_start
  while :; do
    heartbeat
    resume
    take_request
    [ "$once" -eq 0 ] || break
    sleep "$poll"
  done
}

main "$@"
