#!/bin/bash
# The scratchpad (Settings > General, off by default): off, its key does nothing; on, Ctrl+Shift+J shows a window of its
# own over the others, what is typed in it is in scratchpad.json, Esc and its key close it and it comes back with its
# text; Ctrl+Alt+J puts the document's selection at its end; its pin lets it go from on top; after a restart it has its
# text, its place and its pin still.
#
# Runs under Xvfb + xfwm4 in an isolated profile, in English, all real keys and clicks (xdotool): note.md open; the
# scratchpad's window found by its title (xdotool search), its on-top state from the window manager (xprop's
# _NET_WM_STATE), its place from xdotool getwindowgeometry, its pin clicked where it is drawn; its text from the file the
# app keeps it in (scratchpad.json, read with python3) and, after the restart, from the window itself (Ctrl+A, Ctrl+C,
# xclip). Needs Xvfb, xfwm4, xdotool, xclip, xprop, python3.
#
#   [CTL=typedownctl] Tools/scratchpad-check.sh [path to Typedown.Uno] [display number]
set -u
HERE=$(cd "$(dirname "$0")/.." && pwd)
UNO=${1:-$HERE/Typedown.Uno/bin/Debug/net9.0-desktop/Typedown.Uno}
D=${2:-89}
CTL=${CTL:-"${DOTNET:-$HOME/.dotnet/dotnet} $HERE/Typedown.Cli/bin/Debug/net9.0/typedownctl.dll"}
T=$(mktemp -d /tmp/typedown-scratchpad.XXXXXX)
stop_app() {
  if [ -n "${APP:-}" ]; then kill "$APP" 2>/dev/null; for _ in $(seq 1 30); do kill -0 "$APP" 2>/dev/null || break; sleep 0.5; done; kill -9 "$APP" 2>/dev/null; wait "$APP" 2>/dev/null; fi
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
printf '# Note\n\nPick this line.\n' > "$T/docs/note.md"
( cd "$T/docs" && md5sum *.md > "$T/sums.before" )
settings() { printf '{ "AllowLocalAutomation": true, "FileStartupAction": 0, "FolderStartupAction": 0, "Language": "en", "AutoSave": false, "ScratchpadEnabled": %s }' "$1" > "$T/data/Typedown.Uno/settings.json"; }
PAD=$T/data/Typedown.Uno/scratchpad.json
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
start_app() {
  rm -f "$SOCK"
  "$UNO" "$T/docs/note.md" >> "$LOG" 2>&1 & APP=$!
  for _ in $(seq 1 60); do [ -S "$SOCK" ] && break; sleep 0.5; done
  until_ok 'ctl documents 2>/dev/null | grep -q note.md' 30 || { tail -30 "$LOG"; fail "note.md not open through typedownctl (CTL built? the app up?)"; end; }
  sleep 4
  MAIN=$(xdotool search --onlyvisible --name "note" | tail -1); xdotool windowactivate --sync "$MAIN" 2>/dev/null; sleep 0.5
  # The keyboard in the document.
  xdotool mousemove 600 400 click 1; sleep 0.5
}
pad_window() { xdotool search --onlyvisible --name "^Scratchpad" 2>/dev/null | head -1; }
pad_text() { python3 -c 'import json,sys; print(json.load(open(sys.argv[1], encoding="utf-8"))["text"].replace("\n", "|"))' "$PAD" 2>/dev/null; }
clip() { xclip -selection clipboard -o 2>/dev/null; }

# 1. Off (the default): Ctrl+Shift+J shows nothing, nothing written.
settings false
start_app
xdotool key ctrl+shift+j; sleep 2
[ -z "$(pad_window)" ] && ! grep -q "scratchpad: shown" "$LOG" && [ ! -e "$PAD" ] && pass "off: Ctrl+Shift+J shows no scratchpad, nothing written" \
  || fail "off: a scratchpad window '$(pad_window)', the log: $(grep scratchpad "$LOG" | tail -2)"
stop_app

# 2. On: Ctrl+Shift+J shows it, in front, on top, the keyboard in its box; what is typed is saved.
settings true
start_app
xdotool key ctrl+shift+j
until_ok '[ -n "$(pad_window)" ]' 8 && pass "on: Ctrl+Shift+J shows the scratchpad's window ($(xdotool getwindowname "$(pad_window)"))" || { fail "on: no scratchpad window; the log: $(grep scratchpad "$LOG" | tail -3)"; end; }
W=$(pad_window); sleep 1.5
until_ok '[ "$(xdotool getactivewindow 2>/dev/null)" = "$W" ]' 5 && pass "the scratchpad is the window in front" || fail "the window in front is $(xdotool getactivewindow) ($(xdotool getwindowname "$(xdotool getactivewindow)")), not the scratchpad's $W"
xprop -id "$W" _NET_WM_STATE 2>/dev/null | grep -q _NET_WM_STATE_ABOVE && pass "kept on top (_NET_WM_STATE_ABOVE)" || fail "not on top: $(xprop -id "$W" _NET_WM_STATE 2>&1)"
xdotool type --delay 40 "first note"; xdotool key Return; xdotool type --delay 40 "second line"
until_ok '[ "$(pad_text)" = "first note|second line" ]' 5 && pass "what is typed is in scratchpad.json ($(pad_text))" || fail "scratchpad.json has '$(pad_text)'"
grep -q "Pick this" "$PAD" 2>/dev/null && fail "the document's text in the scratchpad"

# 3. Esc closes it; Ctrl+Shift+J brings it back with its text, the caret at its end; its key in it closes it.
xdotool key Escape
until_ok '[ -z "$(pad_window)" ]' 5 && pass "Esc closes it" || fail "Esc: the scratchpad still shown"
sleep 1; xdotool windowactivate --sync "$MAIN" 2>/dev/null; xdotool mousemove 600 400 click 1; sleep 0.5
xdotool key ctrl+shift+j
until_ok '[ -n "$(pad_window)" ]' 8 || fail "Ctrl+Shift+J the second time: no scratchpad"
sleep 1.5; xdotool type --delay 40 " again"
until_ok '[ "$(pad_text)" = "first note|second line again" ]' 5 && pass "shown again: its text there, typing goes on at the end ($(pad_text))" || fail "shown again: scratchpad.json has '$(pad_text)'"
xdotool key ctrl+shift+j
until_ok '[ -z "$(pad_window)" ]' 5 && pass "its key in it closes it" || fail "Ctrl+Shift+J in the scratchpad: still shown"
ctl documents 2>/dev/null | grep -q '"dirty": *true' && fail "the document was changed by the keys"

# 4. Ctrl+Alt+J in the document: the selected line put at the scratchpad's end after a blank line, the scratchpad shown.
sleep 1; xdotool windowactivate --sync "$MAIN" 2>/dev/null; xdotool mousemove 600 400 click 1; sleep 0.5
xdotool key ctrl+End; sleep 0.3; xdotool key shift+Home; sleep 0.5
xdotool key ctrl+alt+j
until_ok '[ "$(pad_text)" = "first note|second line again||Pick this line." ]' 8 && pass "Ctrl+Alt+J: the selection at the end, a blank line before it ($(pad_text))" || fail "Ctrl+Alt+J: scratchpad.json has '$(pad_text)'; the log: $(grep scratchpad "$LOG" | tail -2)"
until_ok '[ -n "$(pad_window)" ]' 5 && pass "Ctrl+Alt+J shows the scratchpad" || fail "Ctrl+Alt+J: no scratchpad window"
grep -q "scratchpad: put in 15 characters" "$LOG" && pass "the log says how much went in, none of the text" || fail "the log: $(grep 'put in' "$LOG" | tail -1)"

# 5. Its pin (the button at the right of its bar) let go: no longer on top, and so in the settings; moved elsewhere.
W=$(pad_window); sleep 1
geometry() { xdotool getwindowgeometry --shell "$(pad_window)" 2>/dev/null | grep -v '^WINDOW=' | tr '\n' ' '; }
eval "$(xdotool getwindowgeometry --shell "$W")"
xdotool mousemove --window "$W" $((WIDTH - 24)) 18 click 1; sleep 1.5
above() { xprop -id "$(pad_window)" _NET_WM_STATE 2>/dev/null | grep -q _NET_WM_STATE_ABOVE; }
! above && pass "its pin let go: not on top" || fail "its pin clicked: still on top ($(xprop -id "$W" _NET_WM_STATE 2>&1))"
grep -q "scratchpad: on top False" "$LOG" || fail "the log has no 'on top False'"
xdotool windowmove "$W" 120 140; sleep 3
PLACE=$(geometry)

# 6. A restart with it shown: the text there, in the file and in the window (Ctrl+A, Ctrl+C in it), its place and pin.
stop_app
[ "$(pad_text)" = "first note|second line again||Pick this line." ] && pass "the app ended: scratchpad.json kept" || fail "after the end: scratchpad.json has '$(pad_text)'"
until_ok '[ -z "$(pad_window)" ]' 5 || fail "the scratchpad's window outlived the app"
start_app
xdotool key ctrl+shift+j
until_ok '[ -n "$(pad_window)" ]' 8 || fail "after the restart: no scratchpad"
sleep 1.5
printf 'sentinel' | xclip -selection clipboard -i 2>/dev/null
xdotool key ctrl+a; sleep 0.3; xdotool key ctrl+c; sleep 1
[ "$(clip | tr '\n' '|')" = "first note|second line again||Pick this line." ] && pass "after a restart the window has the text (copied from it with its line breaks)" || fail "after a restart the window's text is '$(clip | tr '\n' '|' | od -c | head -3)'"
[ "$(geometry)" = "$PLACE" ] && pass "after a restart where it was moved to, its size ($PLACE)" || fail "after a restart its place is $(geometry), it was $PLACE"
! above && pass "after a restart its pin still let go" || fail "after a restart it is on top again"
xdotool key Escape; sleep 1
( cd "$T/docs" && md5sum *.md > "$T/sums.after" )
cmp -s "$T/sums.before" "$T/sums.after" && pass "the document's file untouched" || fail "note.md changed on disk"
grep -q "unhandled" "$LOG" && fail "an unhandled exception in the log: $(grep unhandled "$LOG" | head -1)"
end
