#!/bin/bash
# View > Hide done items: ticked tasks and list items struck through whole are folded away, each run of them one
# line ("4 hidden · Show"), in the visual editor and reading mode; a click on that line shows the run; the switch off
# shows them all again. The setting is kept: started again, they are folded from the start. Only what is shown
# changes - the text, its saved state and the file stay as they were. The page could do it, but Uno never sent the
# option and had no menu item (Typedown 054ca812e, f222f6fce).
#
# Runs under Xvfb + xfwm4 in an isolated profile, in English: the View menu and its item clicked where they are drawn
# (a 1200x800 screen), reading mode by Ctrl+Shift+R, the run's line clicked - all real input; how far down the text
# goes measured on the screen (ImageMagick's trim of the editor's area), the folds from the app's log ("hide done:
# folds: N folded"), the setting from settings.json, the document through typedownctl (CTL, or build Typedown.Cli
# first) and the file from disk. Needs Xvfb, xfwm4, xdotool, ImageMagick, python3.
#
#   [CTL=typedownctl] Tools/hide-done-check.sh [path to Typedown.Uno] [display number]
set -u
HERE=$(cd "$(dirname "$0")/.." && pwd)
UNO=${1:-$HERE/Typedown.Uno/bin/Debug/net9.0-desktop/Typedown.Uno}
D=${2:-76}
CTL=${CTL:-"${DOTNET:-$HOME/.dotnet/dotnet} $HERE/Typedown.Cli/bin/Debug/net9.0/typedownctl.dll"}
T=$(mktemp -d /tmp/typedown-hide-done.XXXXXX)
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
printf '{ "AllowLocalAutomation": true, "FileStartupAction": 0, "FolderStartupAction": 0, "Language": "en", "AutoSave": false }' > "$SET"
F=$T/docs/tasks.md
printf '# Tasks\n\n- [x] buy milk\n- [x] call Anna\n- [x] book tickets\n- [x] water plants\n- [ ] write the report\n- [x] pay rent\n- [ ] plan the trip\n\n1. ~~first draft~~\n2. ~~second draft~~\n3. ~~third draft~~\n4. final version\n\nThe end.\n' > "$F"
cp "$F" "$T/tasks.orig"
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
ID= LOG=
start() { # $1: log name
  rm -f "$SOCK"
  LOG=$T/$1.log
  "$UNO" "$F" > "$LOG" 2>&1 & APP=$!
  for _ in $(seq 1 60); do [ -S "$SOCK" ] && break; sleep 0.5; done
  ID=
  for _ in $(seq 1 40); do
    ID=$(ctl documents 2>/dev/null | python3 -c 'import json,sys; print(json.load(sys.stdin)["documents"][0]["documentId"])' 2>/dev/null) && [ -n "$ID" ] && break
    sleep 0.5
  done
  [ -n "$ID" ] || { tail -30 "$LOG"; fail "no document through typedownctl (CTL built? the app up?)"; end; }
  until_ok '[ "$(text 2>/dev/null)" = "$(cat "$T/tasks.orig")" ]' 20 || fail "the document did not show its text: $(text 2>/dev/null | head -3)"
  sleep 3
  W=$(xdotool search --onlyvisible --name "Typedown" | tail -1); xdotool windowactivate --sync "$W" 2>/dev/null; sleep 0.5
}
text() { ctl get "$ID" --latest --text | python3 -c 'import json,sys; sys.stdout.write(json.load(sys.stdin)["text"])'; }
saved() { ctl documents | python3 -c 'import json,sys; print(str(json.load(sys.stdin)["documents"][0]["saved"]).lower())'; }
untouched() { cmp -s "$F" "$T/tasks.orig" && [ "$(saved)" = true ] && [ "$(text)" = "$(cat "$T/tasks.orig")" ]; }
# How far down the editor's text is drawn, in pixels from the top of its area (the window's menu bar to its status bar).
n=0
bottom() {
  n=$((n + 1)); import -window root "$T/shot$n.png" 2>/dev/null
  convert "$T/shot$n.png" -crop 980x565+20+75 +repage -fuzz 10% -trim -format '%@' info: 2>/dev/null | python3 -c 'import re,sys; m=re.match(r"(\d+)x(\d+)\+(\d+)\+(\d+)", sys.stdin.read()); print(int(m.group(2))+int(m.group(4)) if m else 0)'
}
setting() { python3 -c 'import json,sys; print(str(json.load(open(sys.argv[1])).get("HideDone","absent")).lower())' "$SET" 2>/dev/null; }
folds() { grep -o 'hide done: folds: [0-9]* folded' "$LOG" | tail -1 | grep -o '[0-9]*'; }
# View > Hide done items. The menu given 2 s to open: with the zoom items it is three rows longer, and on a loaded machine
# 1.2 s was at times too short and the click on the item was lost (1 run in 3 on nuc).
menu() { xdotool mousemove 310 48 click 1; sleep 2; xdotool mousemove 382 215 click 1; sleep 2; }

# 1. Off by default: everything shown.
start first
ALL=$(bottom)
[ "$(setting)" != true ] && [ "$ALL" -gt 300 ] && pass "off by default: every item shown (text down to $ALL px)" || fail "at the start: HideDone $(setting), text down to $ALL px"
xdotool mousemove 600 500 click 1; sleep 0.5

# 2. Turned on from the View menu: the done items folded in the visual editor, three runs; nothing else changes.
menu
until_ok '[ "$(setting)" = true ]' 5 && pass "View > Hide done items turns the setting on (settings.json)" || fail "settings.json says HideDone $(setting)"
until_ok '[ "$(folds)" = 3 ]' 5 && pass "the visual editor folds three runs (the log: $(grep 'hide done: folds' "$LOG" | tail -1 | sed 's/.*hide done: //'))" || fail "folds in the log: '$(folds)'"
b=$(bottom); [ "$b" -lt $((ALL - 80)) ] && pass "the done items are gone from the screen (down to $b px from $ALL)" || fail "turned on: text down to $b px (from $ALL)"
untouched && pass "folded: the document saved, the text and the file as they were" || fail "folding changed something: saved $(saved)"

# 3. Reading mode: still folded; a click on a run's line ("4 hidden · Show") shows that run.
xdotool key ctrl+shift+r; sleep 2.5
r=$(bottom); [ "$r" -lt $((ALL - 80)) ] && pass "reading mode: folded too (down to $r px)" || fail "reading mode: text down to $r px (from $ALL)"
xdotool mousemove 140 175 click 1; sleep 2
o=$(bottom); [ "$o" -gt $((r + 50)) ] && pass "a click on the first run's line shows it (down to $o px)" || fail "a click on the run's line: down to $o px (was $r)"
untouched && pass "the run shown: the document saved, the text and the file as they were" || fail "showing the run changed something: saved $(saved)"
xdotool key ctrl+shift+r; sleep 2.5

# 4. Kept: started again, folded from the start.
stop_app; sleep 1
start second
grep -q 'hide done: turned on' "$LOG" && pass "started again: on from the start (the log)" || fail "started again: no 'turned on' in the log"
b=$(bottom); [ "$b" -lt $((ALL - 80)) ] && pass "started again: the done items folded (down to $b px)" || fail "started again: text down to $b px (from $ALL)"

# 5. Turned off from the View menu: all shown again.
xdotool mousemove 600 500 click 1; sleep 0.5
menu
until_ok '[ "$(setting)" = false ]' 5 && pass "View > Hide done items again turns it off" || fail "settings.json says HideDone $(setting)"
b=$(bottom); [ "$b" -ge $((ALL - 10)) ] && pass "turned off: every item shown again (down to $b px)" || fail "turned off: text down to $b px (from $ALL)"
untouched && pass "at the end: the document saved, the text and the file as they were" || fail "at the end: saved $(saved)"
end
