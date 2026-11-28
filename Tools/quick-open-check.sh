#!/bin/bash
# File > Quick open (Ctrl+P): a few letters of a name, in order, find a file of the side pane's folder ("tdl" finds
# notes/todo-list.md) or one opened lately outside it, and Enter opens it in a tab; Esc closes the box with nothing
# opened; the letters typed go to the box, not into the document. Before, Ctrl+P printed and there was no quick open
# (Typedown 4a65ce39c, fda4eb3af).
#
# Runs under Xvfb + xfwm4 in an isolated profile, in English, the side pane open on the document's folder: Ctrl+P, the
# letters and Enter or Esc typed with real keys (xdotool); which documents are open and which is shown through
# typedownctl (CTL, or build Typedown.Cli first), the files from disk. Needs Xvfb, xfwm4, xdotool, python3.
#
#   [CTL=typedownctl] Tools/quick-open-check.sh [path to Typedown.Uno] [display number]
set -u
HERE=$(cd "$(dirname "$0")/.." && pwd)
UNO=${1:-$HERE/Typedown.Uno/bin/Debug/net9.0-desktop/Typedown.Uno}
D=${2:-86}
CTL=${CTL:-"${DOTNET:-$HOME/.dotnet/dotnet} $HERE/Typedown.Cli/bin/Debug/net9.0/typedownctl.dll"}
T=$(mktemp -d /tmp/typedown-quick-open.XXXXXX)
stop_app() {
  if [ -n "${APP:-}" ]; then kill "$APP" 2>/dev/null; for _ in $(seq 1 30); do kill -0 "$APP" 2>/dev/null || break; sleep 0.5; done; kill -9 "$APP" 2>/dev/null; fi
  APP=
}
cleanup() {
  # The X server goes only after the app has exited (see focus-after-dialog-check.sh).
  stop_app
  [ -n "${WM:-}" ] && kill "$WM" 2>/dev/null
  [ -n "${XV:-}" ] && kill "$XV" 2>/dev/null
  wait 2>/dev/null
  if [ "${ok:-0}" = 1 ]; then rm -rf "$T"; else echo "failure artifacts=$T"; fi
}
trap cleanup EXIT
mkdir -p "$T/home" "$T/data/Typedown.Uno" "$T/run" "$T/docs/notes" "$T/docs/node_modules" "$T/docs/.git" "$T/elsewhere" && chmod 700 "$T/run"
printf '# Alpha\n\nalpha text\n' > "$T/docs/alpha.md"
printf '# Beta\n\nbeta text\n' > "$T/docs/beta.md"
printf '# Todo\n\nthings to do\n' > "$T/docs/notes/todo-list.md"
printf '# Hidden\n' > "$T/docs/node_modules/todo-lib.md"
printf '# Far\n\nfar away\n' > "$T/elsewhere/far-away.md"
( cd "$T" && find docs elsewhere -type f -exec md5sum {} + | sort > "$T/sums.before" )
SET=$T/data/Typedown.Uno/settings.json
# A file opened lately outside the folder, as Open recent has it.
printf '{ "AllowLocalAutomation": true, "FileStartupAction": 0, "FolderStartupAction": 0, "Language": "en", "AutoSave": false, "SidePaneOpen": true, "SidePanePage": 0, "RecentFiles": ["%s"] }' "$T/elsewhere/far-away.md" > "$SET"
Xvfb ":$D" -screen 0 1200x800x24 >/dev/null 2>&1 & XV=$!
sleep 1
DISPLAY=":$D" xfwm4 >/dev/null 2>&1 & WM=$!
sleep 1
export DOTNET_ROOT=${DOTNET_ROOT:-/root/.dotnet} HOME=$T/home XDG_DATA_HOME=$T/data XDG_RUNTIME_DIR=$T/run XDG_CONFIG_HOME=$T/home/.config DISPLAY=":$D" LANG=en_US.UTF-8 LC_ALL=en_US.UTF-8
SOCK=$T/run/typedown/automation.v1.sock
ctl() { $CTL --json --endpoint "$SOCK" "$@"; }
ok=1; pass() { echo "PASS $1"; }; fail() { echo "FAIL $1"; ok=0; }
end() { echo "OVERALL $([ $ok = 1 ] && echo PASS || echo FAIL)"; [ $ok = 1 ]; exit; }
until_ok() { local n=$(( ${2:-10} * 4 )); for _ in $(seq 1 $n); do eval "$1" && return 0; sleep 0.25; done; return 1; }
LOG=$T/app.log
rm -f "$SOCK"
"$UNO" "$T/docs/alpha.md" > "$LOG" 2>&1 & APP=$!
for _ in $(seq 1 60); do [ -S "$SOCK" ] && break; sleep 0.5; done
# The documents open, as "path|active" lines, and the one shown.
docs() { ctl documents 2>/dev/null | python3 -c 'import json,sys; [print("%s|%s" % (d["path"], d["active"])) for d in json.load(sys.stdin)["documents"]]'; }
shown() { docs | awk -F'|' '$2 == "True" { print $1 }'; }
until_ok '[ "$(shown)" = "$T/docs/alpha.md" ]' 30 || { tail -30 "$LOG"; fail "alpha.md not shown through typedownctl (CTL built? the app up?)"; end; }
ID=$(ctl documents | python3 -c 'import json,sys; print(json.load(sys.stdin)["documents"][0]["documentId"])')
text() { ctl get "$ID" --latest --text | python3 -c 'import json,sys; sys.stdout.write(json.load(sys.stdin)["text"])'; }
sleep 3
W=$(xdotool search --onlyvisible --name "Typedown" | tail -1); xdotool windowactivate --sync "$W" 2>/dev/null; sleep 0.5
xdotool mousemove 600 300 click 1; sleep 0.5

# 1. Ctrl+P, "tdl", Enter: notes/todo-list.md (its letters in order) opened and shown; node_modules' todo-lib.md not it.
xdotool key ctrl+p; sleep 1.5
xdotool type --delay 80 'tdl'; sleep 1
xdotool key Return
until_ok '[ "$(shown)" = "$T/docs/notes/todo-list.md" ]' 8 && pass "Ctrl+P, tdl, Enter: notes/todo-list.md opened and shown" || fail "Ctrl+P, tdl, Enter: shown is '$(shown)' (open: $(docs | tr '\n' ' '))"
[ "$(docs | wc -l)" = 2 ] && pass "one tab more (alpha.md and todo-list.md)" || fail "open documents: $(docs | tr '\n' ' ')"
[ "$(text)" = "$(printf '# Alpha\n\nalpha text')" ] && pass "the letters went to the box, not into alpha.md" || fail "alpha.md's text is now '$(text | tr '\n' '/')'"

# 2. A file opened lately, outside the folder: "far" finds it.
xdotool key ctrl+p; sleep 1.5
xdotool type --delay 80 'far'; sleep 1
xdotool key Return
until_ok '[ "$(shown)" = "$T/elsewhere/far-away.md" ]' 8 && pass "Ctrl+P, far, Enter: the recent file outside the folder opened" || fail "Ctrl+P, far, Enter: shown is '$(shown)'"

# 3. Esc: the box closed, nothing opened, nothing typed anywhere.
xdotool key ctrl+p; sleep 1.5
xdotool type --delay 80 'beta'; sleep 1
xdotool key Escape; sleep 1.5
[ "$(shown)" = "$T/elsewhere/far-away.md" ] && [ "$(docs | wc -l)" = 3 ] && pass "Esc closes the box with nothing opened" || fail "after Esc shown is '$(shown)', open: $(docs | tr '\n' ' ')"
# The keyboard back in the document after the box: a letter typed goes into far-away.md.
FID=$(ctl documents | python3 -c 'import json,sys; print([d for d in json.load(sys.stdin)["documents"] if d["active"]][0]["documentId"])')
xdotool key ctrl+End; sleep 0.3; xdotool type --delay 80 'Q'; sleep 1
until_ok 'ctl get "$FID" --latest --text | grep -q "Q"' 5 && pass "after the box the keys go to the document again" || fail "a letter typed after Esc did not reach far-away.md"
xdotool key ctrl+z; sleep 1
grep -q "quick open: 'todo-list.md' chosen" "$LOG" && grep -q "quick open: closed with no file" "$LOG" && pass "the log says what was chosen and that the box was closed with none" || fail "no quick open lines in the log"
( cd "$T" && find docs elsewhere -type f -exec md5sum {} + | sort > "$T/sums.after" )
cmp -s "$T/sums.before" "$T/sums.after" && pass "no file written" || fail "files changed on disk: $(diff "$T/sums.before" "$T/sums.after" | head -3)"
end
