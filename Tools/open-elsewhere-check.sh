#!/bin/bash
# A file open in one window, opened again from another (the Open dialog, another launch of the program), is not opened
# a second time: the window that has it comes to the front with the file's tab shown, and the other window is left as
# it was. A file could be open in two windows: two documents with one path, each save writing over the other's text,
# one crash backup between them (Typedown's open flow does not allow it: FileViewModel.LoadFileNow, OpenNewWindow).
#
# Runs under Xvfb + xfwm4 in an isolated profile (files opened in a tab of the window): two files in window 1 by the
# command line and Ctrl+O, window 2 by Ctrl+Shift+N with a third file by Ctrl+O; then from window 2, Ctrl+O on window
# 1's file, and another launch with window 1's other file - the Open dialog's name typed, all real keys. The windows
# and tabs read through typedownctl (CTL, or build Typedown.Cli first), the front window from the window manager
# (xdotool getactivewindow). Needs Xvfb, xfwm4, xdotool, python3.
#
#   [CTL=typedownctl] Tools/open-elsewhere-check.sh [path to Typedown.Uno] [display number]
set -u
HERE=$(cd "$(dirname "$0")/.." && pwd)
UNO=${1:-$HERE/Typedown.Uno/bin/Debug/net9.0-desktop/Typedown.Uno}
D=${2:-74}
CTL=${CTL:-"${DOTNET:-$HOME/.dotnet/dotnet} $HERE/Typedown.Cli/bin/Debug/net9.0/typedownctl.dll"}
T=$(mktemp -d /tmp/typedown-open-elsewhere.XXXXXX)
cleanup() {
  # The X server goes only after the app has exited (see focus-after-dialog-check.sh).
  if [ -n "${APP:-}" ]; then kill "$APP" 2>/dev/null; for _ in $(seq 1 30); do kill -0 "$APP" 2>/dev/null || break; sleep 0.5; done; kill -9 "$APP" 2>/dev/null; fi
  [ -n "${WM:-}" ] && kill "$WM" 2>/dev/null
  [ -n "${XV:-}" ] && kill "$XV" 2>/dev/null
  wait 2>/dev/null
  if [ "${ok:-0}" = 1 ]; then rm -rf "$T"; else echo "failure artifacts=$T"; fi
}
trap cleanup EXIT
mkdir -p "$T/home" "$T/data/Typedown.Uno" "$T/run" "$T/docs" && chmod 700 "$T/run"
printf '{ "AllowLocalAutomation": true, "FileStartupAction": 0, "FolderStartupAction": 0, "Language": "en", "AutoSave": false, "OpenFilesInNewTab": true }' > "$T/data/Typedown.Uno/settings.json"
A=$T/docs/first.md
C=$T/docs/third.md
B=$T/docs/second.md
N=$T/docs/fourth.md
for f in "$A" "$B" "$C" "$N"; do printf '# %s\n\nText of %s' "$(basename "$f" .md)" "$(basename "$f" .md)" > "$f"; done
Xvfb ":$D" -screen 0 1200x800x24 >/dev/null 2>&1 & XV=$!
sleep 1
DISPLAY=":$D" xfwm4 >/dev/null 2>&1 & WM=$!
sleep 1
export DOTNET_ROOT=${DOTNET_ROOT:-/root/.dotnet} HOME=$T/home XDG_DATA_HOME=$T/data XDG_RUNTIME_DIR=$T/run XDG_CONFIG_HOME=$T/home/.config DISPLAY=":$D"
"$UNO" "$A" > "$T/app.log" 2>&1 & APP=$!
SOCK=$T/run/typedown/automation.v1.sock
for _ in $(seq 1 60); do [ -S "$SOCK" ] && break; sleep 0.5; done
ctl() { $CTL --json --endpoint "$SOCK" "$@"; }
ok=1; pass() { echo "PASS $1"; }; fail() { echo "FAIL $1"; ok=0; }
end() { echo "OVERALL $([ $ok = 1 ] && echo PASS || echo FAIL)"; [ $ok = 1 ]; exit; }
# Every document of every window: path (or -), its window's number (1, 2 in the order first seen), active in it.
docs() { ctl documents 2>/dev/null | python3 -c '
import json,sys
ds=json.load(sys.stdin)["documents"]; order=[]
for d in ds:
    if d["windowId"] not in order: order.append(d["windowId"])
for d in ds: print((d.get("path") or "-"), order.index(d["windowId"]) + 1, str(d["active"]).lower())'; }
windows() { ctl windows | python3 -c 'import json,sys; print(len(json.load(sys.stdin)["windows"]))'; }
count() { docs | grep -c "^$1 "; }
until_ok() { local n=$(( ${2:-10} * 4 )); for _ in $(seq 1 $n); do eval "$1" && return 0; sleep 0.25; done; return 1; }
front() { xdotool getactivewindow 2>/dev/null; }
# The Open dialog (the program's own): the list has the keyboard, Tab goes to the name box; a full path and Enter.
open_dialog() { xdotool key ctrl+o; sleep 2; xdotool key Tab; sleep 0.3; xdotool key ctrl+a; xdotool type --clearmodifiers "$1"; sleep 0.3; xdotool key Return; }
until_ok '[ "$(docs)" = "$A 1 true" ]' 30 || { tail -30 "$T/app.log"; fail "no document through typedownctl (CTL built? the app up?)"; end; }
sleep 2
W1=$(xdotool search --onlyvisible --name "Typedown" | tail -1); xdotool windowactivate --sync "$W1" 2>/dev/null; sleep 0.5
xdotool mousemove 600 400 click 1; sleep 0.5
# Window 1: first.md and third.md (shown); window 2: second.md.
open_dialog "$C"
until_ok '[ "$(docs | tr "\n" ";")" = "$A 1 false;$C 1 true;" ]' 10 && pass "window 1 has first.md and third.md, third.md shown" || { fail "window 1: $(docs | tr '\n' ';')"; end; }
sleep 1; xdotool key ctrl+shift+n
until_ok '[ "$(windows)" = 2 ]' 20 || { fail "Ctrl+Shift+N gave no second window"; end; }
until_ok '[ -n "$(front)" ] && [ "$(front)" != "$W1" ]' 10; W2=$(front)
sleep 3; xdotool mousemove 600 400 click 1; sleep 0.5
open_dialog "$B"
until_ok '[ "$(docs | grep -c "^$B 2 true$")" = 1 ]' 10 && pass "window 2 has second.md" || { fail "window 2: $(docs | tr '\n' ';')"; end; }
[ "$W2" != "$W1" ] && [ "$(front)" = "$W2" ] && pass "window 2 is in front" || fail "front window $(front), window 1 $W1, window 2 $W2"
sleep 1

# 1. From window 2, the Open dialog on first.md (open in window 1, its tab not shown): window 1 comes to the front
# with first.md shown; nothing opens in window 2.
xdotool mousemove 600 400 click 1; sleep 0.5
open_dialog "$A"
until_ok '[ "$(docs | grep -c "^$A 1 true$")" = 1 ]' 10 && pass "window 1 shows first.md's tab" || fail "the documents: $(docs | tr '\n' ';')"
[ "$(count "$A")" = 1 ] && pass "first.md is open once" || fail "first.md is open $(count "$A") times: $(docs | tr '\n' ';')"
[ "$(docs | grep -c ' 2 ')" = 1 ] && pass "window 2 still holds second.md alone" || fail "window 2: $(docs | grep ' 2 ' | tr '\n' ';')"
until_ok '[ "$(front)" = "$W1" ]' 5 && pass "window 1 is brought to the front" || fail "the front window is $(front) ($(xdotool getwindowname "$(front)" 2>/dev/null)), not window 1 ($W1)"
[ "$(windows)" = 2 ] && pass "no window opened" || fail "windows: $(windows)"

# 2. Window 2 in front again, another launch with third.md (open in window 1, not shown): handed over, window 1 comes
# to the front with third.md shown; nothing opens twice.
xdotool windowactivate --sync "$W2" 2>/dev/null; sleep 1
[ "$(front)" = "$W2" ] || fail "window 2 could not be brought back to the front"
timeout 30 "$UNO" "$C" > "$T/second-launch.log" 2>&1
until_ok '[ "$(docs | grep -c "^$C 1 true$")" = 1 ]' 10 && pass "another launch with third.md: window 1 shows third.md's tab" || fail "the documents: $(docs | tr '\n' ';')"
[ "$(count "$C")" = 1 ] && [ "$(docs | wc -l)" = 3 ] && pass "third.md is open once, three documents in all" || fail "the documents: $(docs | tr '\n' ';')"
until_ok '[ "$(front)" = "$W1" ]' 5 && pass "window 1 is brought to the front" || fail "the front window is $(front), not window 1 ($W1)"
[ "$(windows)" = 2 ] && pass "no window opened" || fail "windows: $(windows)"

# typedownctl's open of first.md (open in window 1): the document already open, nothing new.
id_a=$(ctl documents | python3 -c 'import json,sys; print(next(d["documentId"] for d in json.load(sys.stdin)["documents"] if d.get("path") == sys.argv[1]))' "$A")
opened=$(ctl open "$A" | python3 -c 'import json,sys; print(json.load(sys.stdin).get("documentId") or "-")')
[ "$opened" = "$id_a" ] && [ "$(count "$A")" = 1 ] && [ "$(docs | wc -l)" = 3 ] && pass "typedownctl open of first.md gives the document open in window 1, nothing new" || fail "typedownctl open: $opened; the documents: $(docs | tr '\n' ';')"

# 3. Control: from window 2, a file open nowhere opens there.
xdotool windowactivate --sync "$W2" 2>/dev/null; sleep 1; xdotool mousemove 600 400 click 1; sleep 0.5
open_dialog "$N"
until_ok '[ "$(docs | grep -c "^$N 2 true$")" = 1 ]' 10 && pass "a file open nowhere opens in window 2, where it was asked" || fail "the documents: $(docs | tr '\n' ';')"
[ "$(front)" = "$W2" ] && pass "window 2 stays in front" || fail "the front window is $(front), not window 2 ($W2)"
grep -c 'is open in another window; that window shown' "$T/app.log" | grep -qx 2 && pass "the log says so for the two opens of a file open elsewhere" || echo "INFO log lines: $(grep -c 'is open in another window' "$T/app.log")"
end
