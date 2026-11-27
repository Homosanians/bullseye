# The parts the gate measurement scripts share (sourced by measure-1f.sh and measure-1g.sh, never run alone): the box from the
# owner's environment, the API with the box's certificate checked, settings changed and put back, the processes' /proc figures, and
# the scrub that keeps addresses, user names and passwords out of anything printed or written.
#
# The caller sets "me" (its name, for messages) and "work" (a private directory for the cookie jar and the restore list) before
# gate_init, and calls put_back from its exit trap.
# shellcheck shell=bash

me="${me:-gate}"

# Under set -x every command, the sign-in's password among them, would be printed: refused.
case "$-" in *x*) echo "$me: refusing to run with set -x (bash -x): it would print the password" >&2; exit 2 ;; esac

# gate_init: the box, the admin and the certificate check, from the environment (see the callers' usage).
gate_init() {
  work="${work:?the caller sets work}"
  local raw="${BULLSEYE_URL:?set BULLSEYE_URL to the server, such as https://192.0.2.10}"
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
  else echo "$me: set BULLSEYE_CACERT or BULLSEYE_PINNEDPUBKEY: the server's certificate is checked" >&2; exit 2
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
  hidden="$work/hidden"
  # An ssh user and host in BULLSEYE_DOCKER (such as "ssh admin@192.0.2.10 docker"): hidden as the box's own.
  local word
  for word in "${docker[@]}"; do
    case "$word" in *@*) printf '%s\n%s\n' "${word%%@*}" "${word#*@}" >>"$hidden" ;; esac
  done
  touch "$hidden"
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
    GATE_HOST="${box_host:-}" GATE_NAME="${user:-}" GATE_HIDDEN="${hidden:-}" awk '
      # From the environment, not -v: awk would read the backslashes of a password as escapes.
      BEGIN {
        host = ENVIRON["GATE_HOST"]; name = ENVIRON["GATE_NAME"]; secret = ENVIRON["BULLSEYE_PASSWORD"]
        # The other names to hide, a line each: the cameras'"'"' hosts, and the ssh user and host of BULLSEYE_DOCKER.
        n = 0
        if (ENVIRON["GATE_HIDDEN"] != "") while ((getline word < ENVIRON["GATE_HIDDEN"]) > 0) if (length(word) >= 3) words[++n] = word
      }
      function hide(text, word, with,   at, out) {
        if (length(word) < 3) return text
        out = ""
        while ((at = index(text, word)) > 0) { out = out substr(text, 1, at - 1) with; text = substr(text, at + length(word)) }
        return out text
      }
      {
        line = hide($0, secret, "<password>"); line = hide(line, host, "<box>"); line = hide(line, name, "<user>")
        for (i = 1; i <= n; i++) line = hide(line, words[i], "<host>")
        print line
      }'
}

# hide_hosts_of <devices JSON>: every camera's address host (as GET devices answers it) hidden by the scrub from now on.
hide_hosts_of() {
  [ -n "${hidden:-}" ] || return 0
  printf '%s' "$1" | { grep -o '"address":"[^"]*"' || true; } | sed 's/^"address":"//; s/"$//; s#^[a-zA-Z0-9+.-]*://##; s#/.*##; s#.*@##; s#^\[##; s#\]\{0,1\}:[0-9]*$##; s#\]$##' |
    { grep -v '^$' || true; } >>"$hidden"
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
  [ -n "$found" ] || { echo "$me: the server does not answer the setting $2" >&2; return 1; }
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
    if [ -z "$now" ] || [ -z "$source" ]; then echo "$me: the server's answer for $path on $layer cannot be read" >&2; exit 1; fi
    if { [ "$layer" = global ] && [ "$source" = global ]; } || { [ "$layer" != global ] && [ "$source" = camera ]; }; then
      echo "$layer $path value $now" >>"$restore"
    else
      echo "$layer $path inherit" >>"$restore"
    fi
  fi
  api PATCH "$route" "{\"values\":{\"$path\":$value}}" >/dev/null
}

# put_back: every changed setting as it was, in reverse order.
# A setting that could not be put back stays in the restore list (and is printed: its layer, path and value or "inherit", nothing
# private), and put_back fails.
put_back() {
  local layer path how value route ok failed=0
  [ -s "${restore:-}" ] || return 0
  : >"$restore.left"
  while read -r layer path how value; do
    if [ "$layer" = global ]; then route=settings; else route="devices/$layer/settings"; fi
    ok=0
    if [ "$how" = value ]; then api PATCH "$route" "{\"values\":{\"$path\":$value}}" >/dev/null || ok=$?
    else api PATCH "$route" "{\"inherit\":[\"$path\"]}" >/dev/null || ok=$?
    fi
    if [ "$ok" != 0 ]; then
      failed=1
      echo "$me: could not put back: $layer $path ${value:-$how}" >&2
      echo "$layer $path $how${value:+ $value}" >>"$restore.left"
    fi
  done < <(tac "$restore" 2>/dev/null || awk '{ lines[NR] = $0 } END { for (i = NR; i > 0; i--) print lines[i] }' "$restore")
  # Kept in the order they were noted, so a later put_back undoes them in reverse again.
  tac "$restore.left" 2>/dev/null >"$restore" || awk '{ lines[NR] = $0 } END { for (i = NR; i > 0; i--) print lines[i] }' "$restore.left" >"$restore"
  rm -f "$restore.left"
  return "$failed"
}

# gate_finish <exit code> [<message when all went well>]: the exit trap's work, never interrupted (Ctrl-C is ignored from here on).
# Every changed setting put back; the session closed and the cookie jar removed on every path. When a setting could not be put back,
# the working directory and its restore list are kept, and the exit is 3, whatever it was.
gate_finish() {
  local code="$1"
  trap '' INT TERM
  if ! put_back; then
    echo "$me: the settings above were not put back: set them by hand (the list is kept in $restore)" >&2
    api DELETE session >/dev/null 2>&1 || true
    rm -f "$jar"
    exit 3
  fi
  api DELETE session >/dev/null 2>&1 || true
  rm -f "$jar"
  rm -rf "$work"
  if [ "$code" = 0 ] && [ -n "${2:-}" ]; then echo "$2" >&2; fi
  exit "$code"
}

# in_box <command>...: a command run in the box's container; docker's and ssh's errors (which can name the box and its user) scrubbed.
# sh_quote <text>: the text as one single-quoted word for a POSIX shell.
sh_quote() {
  local s="$1" q="'" r="'\''"
  printf "'%s'" "${s//"$q"/"$r"}"
}

in_box() {
  local code=0 errors="$work/in_box.$BASHPID.err"
  if [ "$(basename "${docker[0]}")" = ssh ]; then
    # ssh joins its arguments into one line for the remote shell, which splits them again: quote each for sh first.
    local quoted="" arg
    for arg in "$@"; do quoted+=" $(sh_quote "$arg")"; done
    "${docker[@]:0:${#docker[@]}-1}" "${docker[-1]} exec $container$quoted" 2>"$errors" || code=$?
  else
    "${docker[@]}" exec "$container" "$@" 2>"$errors" || code=$?
  fi
  scrub <"$errors" >&2
  rm -f "$errors"
  return "$code"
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
