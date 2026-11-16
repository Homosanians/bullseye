# The parts the gate measurement scripts share (sourced by measure-1f.sh and measure-1g.sh, never run alone): the box from the
# owner's environment, the API with the box's certificate checked, settings changed and put back, the processes' /proc figures, and
# the scrub that keeps addresses, user names and passwords out of anything printed or written.
#
# The caller sets "me" (its name, for messages) and "work" (a private directory for the cookie jar and the restore list) before
# gate_init, and calls put_back from its exit trap.
# shellcheck shell=bash

me="${me:-gate}"

# gate_init: the box, the admin and the certificate check, from the environment (see the callers' usage).
gate_init() {
  work="${work:?the caller sets work}"
  local raw="${BULLSEYE_URL:?set BULLSEYE_URL to the box, such as https://192.0.2.10}"
  url="${raw%/}/api/v1"
  # The box's host as given, for the scrub: a name is no address, so no pattern would catch it.
  box_host="${raw#*://}"
  box_host="${box_host%%/*}"
  box_host="${box_host##*@}"
  box_host="${box_host%:*}"
  user="${BULLSEYE_USER:?set BULLSEYE_USER to an admin}"
  : "${BULLSEYE_PASSWORD:?set BULLSEYE_PASSWORD to the admin password}"
  container="${BULLSEYE_CONTAINER:-bullseye}"
  read -r -a docker <<<"${BULLSEYE_DOCKER:-docker}"
  tls=()
  if [ -n "${BULLSEYE_CACERT:-}" ]; then tls=(--cacert "$BULLSEYE_CACERT")
  elif [ -n "${BULLSEYE_PINNEDPUBKEY:-}" ]; then tls=(--insecure --pinnedpubkey "$BULLSEYE_PINNEDPUBKEY")
  else echo "$me: set BULLSEYE_CACERT or BULLSEYE_PINNEDPUBKEY: the box's certificate is checked" >&2; exit 2
  fi
  # Git Bash on Windows: curl and docker are Windows programs; give them C:/... paths and keep MSYS from rewriting the arguments of
  # the commands run inside the container.
  if command -v cygpath >/dev/null 2>&1; then
    work="$(cygpath -m "$work")"
    export MSYS_NO_PATHCONV=1
  fi
  jar="$work/cookies"
  restore="$work/restore"   # lines: <layer> <path> value <json> | <layer> <path> inherit; layer = global or a camera id
  : >"$restore"
}

# scrub: standard input with every rtsp(s) URL, user:password@, IPv4 and IPv6 address, the box's host and the admin's name and
# password replaced. Everything a gate script prints or writes from the box passes through it.
scrub() {
  sed -E \
    -e 's#rtsps?://[^[:space:]"'"'"'<>]*#<rtsp>#g' \
    -e 's#[A-Za-z0-9._%+-]+:[^[:space:]@/"'"'"']+@#<credentials>@#g' \
    -e 's#\[?([0-9a-fA-F]{1,4}:){5,7}[0-9a-fA-F]{1,4}\]?#<ip>#g' \
    -e 's#\[?[0-9a-fA-F]{0,4}::[0-9a-fA-F:]*[0-9a-fA-F]\]?#<ip>#g' \
    -e ':ipv4' -e 's#(^|[^0-9.])([0-9]{1,3}\.){3}[0-9]{1,3}([^0-9.]|$)#\1<ip>\3#' -e 't ipv4' |
    GATE_HOST="${box_host:-}" GATE_NAME="${user:-}" awk '
      # From the environment, not -v: awk would read the backslashes of a password as escapes.
      BEGIN { host = ENVIRON["GATE_HOST"]; name = ENVIRON["GATE_NAME"]; secret = ENVIRON["BULLSEYE_PASSWORD"] }
      function hide(text, word, with,   at, out) {
        if (length(word) < 3) return text
        out = ""
        while ((at = index(text, word)) > 0) { out = out substr(text, 1, at - 1) with; text = substr(text, at + length(word)) }
        return out text
      }
      { line = hide($0, secret, "<password>"); line = hide(line, host, "<box>"); print hide(line, name, "<user>") }'
}

# api <method> <path> [<json body>]: the body of the answer; fails on a status of 400 or more. curl's own error (which names the
# box) is scrubbed before it is shown.
api() {
  local body=() code=0
  [ $# -lt 3 ] || body=(--header 'Content-Type: application/json' --data-binary @-)
  if [ $# -ge 3 ]; then
    printf '%s' "$3" | curl --silent --show-error --fail "${tls[@]}" --cookie "$jar" --cookie-jar "$jar" \
      --header 'Sec-Fetch-Site: same-origin' --request "$1" "${body[@]}" "$url/$2" 2>"$work/curl.err" || code=$?
  else
    curl --silent --show-error --fail "${tls[@]}" --cookie "$jar" --cookie-jar "$jar" \
      --header 'Sec-Fetch-Site: same-origin' --request "$1" "$url/$2" 2>"$work/curl.err" || code=$?
  fi
  if [ "$code" != 0 ]; then scrub <"$work/curl.err" >&2; fi
  rm -f "$work/curl.err"
  return "$code"
}

# sign_in: a session for the admin, the password read by curl from standard input (never on a command line).
sign_in() {
  local code=0
  printf '{"username":%s,"password":%s}' "$(json_string "$user")" "$(json_string "$BULLSEYE_PASSWORD")" |
    curl --silent --show-error --fail "${tls[@]}" --cookie-jar "$jar" --header 'Sec-Fetch-Site: same-origin' \
      --header 'Content-Type: application/json' --data-binary @- "$url/session" >/dev/null 2>"$work/curl.err" || code=$?
  if [ "$code" != 0 ]; then scrub <"$work/curl.err" >&2; echo "$me: could not sign in" >&2; exit 2; fi
  rm -f "$work/curl.err"
}

# json_string <text>: the text as a JSON string.
json_string() {
  local text="${1//\\/\\\\}"
  text="${text//\"/\\\"}"
  printf '"%s"' "$text"
}

# setting <settings JSON> <path>: "<value> <source>" of one setting, as GET settings answers it (path, value, source in that order).
setting() {
  local found
  found="$(printf '%s' "$1" | grep -o "{\"path\":\"${2//./\\.}\",\"value\":[^,]*,\"source\":\"[a-z]*\"" | head -n 1)" || true
  [ -n "$found" ] || { echo "$me: the box does not answer the setting $2" >&2; return 1; }
  printf '%s %s\n' "$(printf '%s' "$found" | sed 's/.*"value":\(.*\),"source".*/\1/')" "$(printf '%s' "$found" | sed 's/.*"source":"\([a-z]*\)"/\1/')"
}

# change <layer> <path> <json value>: sets a setting through the API, after noting how to put it back (once per layer and path).
change() {
  local layer="$1" path="$2" value="$3" route answer parsed now source
  if [ "$layer" = global ]; then route=settings; else route="devices/$layer/settings"; fi
  if ! grep -q "^$layer $path " "$restore"; then
    answer="$(api GET "$route")"
    # A setting that cannot be read is never changed: without its source, putting it back could overwrite the owner's value.
    if ! parsed="$(setting "$answer" "$path")"; then exit 1; fi
    read -r now source <<<"$parsed"
    if [ -z "$now" ] || [ -z "$source" ]; then echo "$me: the box's answer for $path on $layer cannot be read" >&2; exit 1; fi
    if { [ "$layer" = global ] && [ "$source" = global ]; } || { [ "$layer" != global ] && [ "$source" = camera ]; }; then
      echo "$layer $path value $now" >>"$restore"
    else
      echo "$layer $path inherit" >>"$restore"
    fi
  fi
  api PATCH "$route" "{\"values\":{\"$path\":$value}}" >/dev/null
}

# put_back: every changed setting as it was, in reverse order.
put_back() {
  local layer path how value route
  [ -f "${restore:-}" ] || return 0
  while read -r layer path how value; do
    if [ "$layer" = global ]; then route=settings; else route="devices/$layer/settings"; fi
    if [ "$how" = value ]; then api PATCH "$route" "{\"values\":{\"$path\":$value}}" >/dev/null || echo "$me: could not put $path back on $layer" >&2
    else api PATCH "$route" "{\"inherit\":[\"$path\"]}" >/dev/null || echo "$me: could not put $path back on $layer" >&2
    fi
  done < <(tac "$restore" 2>/dev/null || awk '{ lines[NR] = $0 } END { for (i = NR; i > 0; i--) print lines[i] }' "$restore")
  : >"$restore"
}

# in_box <command>...: a command run in the box's container.
in_box() {
  "${docker[@]}" exec "$container" "$@"
}

# sample: one line per process, "<name> <utime+stime ticks> <VmRSS kB>", "-" for a process that is not running.
sample() {
  in_box sh -c '
    for name in media control ai; do
      pid=$(cat "/tmp/bullseye-$name.pid" 2>/dev/null || true)
      if [ -n "$pid" ] && [ -r "/proc/$pid/stat" ]; then
        ticks=$(awk "{ sub(/^.*\) /, \"\"); print \$12 + \$13 }" "/proc/$pid/stat")
        rss=$(awk "/^VmRSS:/ { print \$2 }" "/proc/$pid/status")
        echo "$name ${ticks:--} ${rss:--}"
      else
        echo "$name - -"
      fi
    done'
}

# clock_hz: the kernel's USER_HZ in the container, 100 on Linux; getconf says so where the image has it.
clock_hz() {
  in_box sh -c 'getconf CLK_TCK 2>/dev/null || echo 100'
}
