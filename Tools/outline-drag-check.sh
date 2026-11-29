#!/bin/bash
# A heading dragged in the side pane's outline moves its section in the document (Typedown 7fdbe8e72, e8fe8b1e5): let go
# on a row's upper third, before that heading; on its middle, into it as its last sub-section, the levels lowered with it;
# Ctrl+Z puts the document back in one step. Into its own section nothing moves; in reading mode no drag. The file on disk
# is not written (nothing saved). Before, the outline's rows could only be clicked.
#
# Runs under Xvfb + xfwm4 in an isolated profile, in English, the outline open in the side pane (a 1200x800 screen): the
# drags are real (xdotool: the button pressed on a row, the pointer moved in steps, let go), Ctrl+Z and Ctrl+Shift+R real
# keys; the document's text through typedownctl (CTL, or build Typedown.Cli first), the file from disk, the drags in the
# app's log ("outline: ..."). Needs Xvfb, xfwm4, xdotool, python3.
#
#   [CTL=typedownctl] Tools/outline-drag-check.sh [path to Typedown.Uno] [display number]
set -u
HERE=$(cd "$(dirname "$0")/.." && pwd)
UNO=${1:-$HERE/Typedown.Uno/bin/Debug/net9.0-desktop/Typedown.Uno}
D=${2:-78}
CTL=${CTL:-"${DOTNET:-$HOME/.dotnet/dotnet} $HERE/Typedown.Cli/bin/Debug/net9.0/typedownctl.dll"}
T=$(mktemp -d /tmp/typedown-outline-drag.XXXXXX)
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
mkdir -p "$T/home" "$T/data/Typedown.Uno" "$T/run" "$T/docs" && chmod 700 "$T/run"
SET=$T/data/Typedown.Uno/settings.json
printf '{ "AllowLocalAutomation": true, "FileStartupAction": 0, "FolderStartupAction": 0, "Language": "en", "AutoSave": false, "SidePaneOpen": true, "SidePanePage": 1 }' > "$SET"
F=$T/docs/sections.md
printf '# Alpha\n\nText a.\n\n## Alpha one\n\nText a1.\n\n# Beta\n\nText b.\n\n## Beta one\n\nText b1.\n\n# Gamma\n\nText g.\n' > "$F"
cp "$F" "$T/sections.orig"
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
ID= LOG=$T/app.log
rm -f "$SOCK"
"$UNO" "$F" > "$LOG" 2>&1 & APP=$!
for _ in $(seq 1 60); do [ -S "$SOCK" ] && break; sleep 0.5; done
for _ in $(seq 1 40); do
  ID=$(ctl documents 2>/dev/null | python3 -c 'import json,sys; print(json.load(sys.stdin)["documents"][0]["documentId"])' 2>/dev/null) && [ -n "$ID" ] && break
  sleep 0.5
done
[ -n "$ID" ] || { tail -30 "$LOG"; fail "no document through typedownctl (CTL built? the app up?)"; end; }
text() { ctl get "$ID" --latest --text | python3 -c 'import json,sys; sys.stdout.write(json.load(sys.stdin)["text"])'; }
# The document's lines that are not blank, one after another: what the moves are checked by (blank lines between
# blocks are the page's to write).
lines() { text | python3 -c 'import sys; print(" / ".join(l for l in sys.stdin.read().split("\n") if l.strip()))'; }
headings() { text | python3 -c 'import sys; print(", ".join(l for l in sys.stdin.read().split("\n") if l.startswith("#")))'; }
original() { [ "$(text)" = "$(cat "$T/sections.orig")" ]; }
until_ok 'original 2>/dev/null' 20 || fail "the document did not show its text: $(text | head -3)"
sleep 3
W=$(xdotool search --onlyvisible --name "Typedown" | tail -1); xdotool windowactivate --sync "$W" 2>/dev/null; sleep 0.5
# The outline's rows: Alpha, Alpha one, Beta, Beta one, Gamma - 40 px each from 118 px down the screen.
row() { echo $((138 + 40 * $1)); }
# A heading's row dragged: pressed at $1 (its row's middle), moved in steps, let go at $2.
drag() {
  local from=$1 to=$2 y step
  xdotool mousemove 60 "$from"; sleep 0.3; xdotool mousedown 1; sleep 0.3
  step=$(( (to - from) / 8 )); [ $step = 0 ] && step=1
  for y in $(seq $((from + step / 2)) $step "$to") "$to"; do xdotool mousemove 60 "$y"; sleep 0.12; done
  sleep 0.5; xdotool mouseup 1; sleep 2
}
ORIG=$(lines)

# 1. Gamma let go on Beta's upper third: before Beta.
drag "$(row 4)" $(( $(row 2) - 13 ))
WANT="# Alpha / Text a. / ## Alpha one / Text a1. / # Gamma / Text g. / # Beta / Text b. / ## Beta one / Text b1."
until_ok '[ "$(lines)" = "$WANT" ]' 5 && pass "Gamma dragged onto Beta's upper third goes before Beta ($(headings))" || fail "after the drag: $(lines)"
grep -q 'outline: section .* dropped before' "$LOG" && pass "the log says the drop (before)" || fail "no drop in the log: $(grep 'outline:' "$LOG" | tail -3)"
cmp -s "$F" "$T/sections.orig" && pass "the file on disk not written" || fail "the file changed on disk"

# 2. Ctrl+Z (the keyboard in the outline): the document as it was, in one step.
xdotool key ctrl+z; sleep 1.5
until_ok 'original' 5 && pass "Ctrl+Z puts the document back" || fail "after Ctrl+Z: $(lines)"
sleep 2

# 3. Beta let go on the middle of Alpha one: into it, its last sub-section, the levels one lower.
drag "$(row 2)" "$(row 1)"
WANT="# Alpha / Text a. / ## Alpha one / Text a1. / ### Beta / Text b. / #### Beta one / Text b1. / # Gamma / Text g."
until_ok '[ "$(lines)" = "$WANT" ]' 5 && pass "Beta dragged onto the middle of Alpha one goes into it, its levels lowered (### Beta, #### Beta one)" || fail "after the drag into Alpha one: $(lines)"
xdotool key ctrl+z; sleep 1.5
until_ok 'original' 5 && pass "Ctrl+Z puts it back" || fail "after Ctrl+Z: $(lines)"
sleep 2

# 4. Alpha onto Alpha one, its own section: nothing moves.
drag "$(row 0)" "$(row 1)"
sleep 1
original && pass "a heading let go on its own section moves nothing" || fail "dropped on its own section: $(lines)"
grep -q 'outline: section .* dropped nowhere' "$LOG" && pass "the log says it was dropped nowhere" || fail "the log: $(grep 'outline:' "$LOG" | tail -2)"

# 5. Reading mode: no drag.
xdotool mousemove 700 600 click 1; sleep 0.5; xdotool key ctrl+shift+r; sleep 2.5
drag "$(row 4)" $(( $(row 2) - 13 ))
sleep 1
original && pass "in reading mode a drag moves nothing" || fail "in reading mode: $(lines)"
grep -q 'outline: drag of .* refused (reading mode)' "$LOG" && pass "the log says the drag was refused in reading mode" || fail "the log: $(grep 'outline:' "$LOG" | tail -2)"
xdotool mousemove 700 600 click 1; sleep 0.5; xdotool key ctrl+shift+r; sleep 2
cmp -s "$F" "$T/sections.orig" && pass "the file on disk untouched throughout" || fail "the file changed on disk"
end
