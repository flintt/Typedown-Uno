#!/bin/bash
# A file changed on disk while it has unsaved changes here: with Ask before reloading off and Reload even with unsaved
# changes on, the disk's version goes in with no question, the changes here kept as a copy in Backup/Kept and one Ctrl+Z
# back; with the switch off (the asking off too) it is asked about, the text here kept until answered. Before, the first
# reloaded and threw the changes away, the second kept them silently (Typedown PR #5, 3b527bd38).
#
# Runs under Xvfb + xfwm4 in an isolated profile, in English, started twice with the two settings: the edit, Ctrl+Z and
# Esc typed with real keys (xdotool), the file written by another program (python3); the document's text and saved state
# through typedownctl (CTL, or build Typedown.Cli first), the kept copy from the app's data folder, the question seen on
# the screen (ImageMagick: the window dimmed under it). Needs Xvfb, xfwm4, xdotool, ImageMagick, python3.
#
#   [CTL=typedownctl] Tools/reload-unsaved-check.sh [path to Typedown.Uno] [display number]
set -u
HERE=$(cd "$(dirname "$0")/.." && pwd)
UNO=${1:-$HERE/Typedown.Uno/bin/Debug/net9.0-desktop/Typedown.Uno}
D=${2:-90}
CTL=${CTL:-"${DOTNET:-$HOME/.dotnet/dotnet} $HERE/Typedown.Cli/bin/Debug/net9.0/typedownctl.dll"}
T=$(mktemp -d /tmp/typedown-reload-unsaved.XXXXXX)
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
KEPT=$T/data/Typedown.Uno/Backup/Kept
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
text() { ctl get "$ID" --latest --text 2>/dev/null | python3 -c 'import json,sys; sys.stdout.write(json.load(sys.stdin)["text"])' 2>/dev/null; }
saved() { ctl get "$ID" 2>/dev/null | python3 -c 'import json,sys; print(json.load(sys.stdin)["saved"])' 2>/dev/null; }
# Started with Ask before reloading off and the switch ($1: true or false), on a file of its own (note-true.md,
# note-false.md: no backup or caret of the first run's met by the second); edited by hand ("Mine").
start() {
  stop_app
  F=$T/docs/note-$1.md
  printf '# Note\n\nOriginal line.\n' > "$F"
  printf '{ "AllowLocalAutomation": true, "FileStartupAction": 0, "FolderStartupAction": 0, "Language": "en", "AutoSave": false, "AskBeforeReload": false, "AutoReload": %s }' "$1" > "$T/data/Typedown.Uno/settings.json"
  LOG=$T/app-$1.log
  rm -f "$SOCK"
  "$UNO" "$F" > "$LOG" 2>&1 & APP=$!
  for _ in $(seq 1 60); do [ -S "$SOCK" ] && break; sleep 0.5; done
  ID=
  for _ in $(seq 1 40); do
    ID=$(ctl documents 2>/dev/null | python3 -c 'import json,sys; print(json.load(sys.stdin)["documents"][0]["documentId"])' 2>/dev/null) && [ -n "$ID" ] && break
    sleep 0.5
  done
  [ -n "$ID" ] || { tail -30 "$LOG"; fail "no document through typedownctl (CTL built? the app up?)"; end; }
  until_ok '[ "$(text)" = "$(printf "# Note\n\nOriginal line.")" ]' 20 || fail "the document did not show its text"
  sleep 3
  W=$(xdotool search --onlyvisible --name "Typedown" | tail -1); xdotool windowactivate --sync "$W" 2>/dev/null; sleep 0.5
  xdotool mousemove 600 300 click 1; sleep 0.3; xdotool key ctrl+End; xdotool type --delay 60 ' Mine'; sleep 1.5
  until_ok '[ "$(text)" = "$(printf "# Note\n\nOriginal line. Mine")" ] && [ "$(saved)" = False ]' 5 && pass "edited by hand, not saved" || fail "after typing the text is '$(text | tr '\n' '/')', saved $(saved)"
}
# Another program writes the file.
disk() { python3 -c 'import sys; open(sys.argv[1], "w").write("# Note\n\nWritten elsewhere.\n")' "$F"; }
DISK=$(printf '# Note\n\nWritten elsewhere.')

# 1. The switch on: the disk's version in with no question; the changes here a copy in Backup/Kept and one Ctrl+Z back.
start true
disk
until_ok '[ "$(text)" = "$DISK" ]' 10 && pass "switch on: the disk's version in with no question" || fail "switch on: the text is '$(text | tr '\n' '/')'"
[ "$(saved)" = True ] && pass "switch on: the document saved (it is the file's)" || fail "switch on: saved is $(saved)"
COPY=$(ls "$KEPT"/note-true\ *\ unsaved.md 2>/dev/null | head -1)
[ -n "$COPY" ] && grep -q "Original line. Mine" "$COPY" && pass "switch on: the changes here kept as $(basename "$COPY")" || fail "switch on: no kept copy with the changes in $KEPT ($(ls "$KEPT" 2>/dev/null | tr '\n' ' '))"
xdotool key ctrl+z; sleep 1.5
until_ok '[ "$(text)" = "$(printf "# Note\n\nOriginal line. Mine")" ]' 5 && pass "switch on: Ctrl+Z brings the changes back" || fail "switch on: after Ctrl+Z the text is '$(text | tr '\n' '/')'"
grep -q "reloaded without a question; the changes here kept as" "$LOG" && pass "switch on: the log says where the copy went" || fail "switch on: no reload line in the log"

# 2. The switch off (the asking off too): asked, the text here kept meanwhile; Esc (Keep mine) keeps it.
rm -rf "$KEPT"
start false
import -window root -crop 400x200+300+300 +repage "$T/before.png" 2>/dev/null
disk; sleep 3
import -window root -crop 400x200+300+300 +repage "$T/asked.png" 2>/dev/null
AE=$(compare -metric AE "$T/before.png" "$T/asked.png" null: 2>&1 | cut -d' ' -f1)
[ "${AE:-0}" -gt 5000 ] 2>/dev/null && pass "switch off: asked (a dialog over the window, $AE pixels changed)" || fail "switch off: no question seen ($AE pixels changed)"
[ "$(text)" = "$(printf "# Note\n\nOriginal line. Mine")" ] && pass "switch off: the text here kept while asked" || fail "switch off: the text is '$(text | tr '\n' '/')'"
xdotool key Escape; sleep 1.5
[ "$(text)" = "$(printf "# Note\n\nOriginal line. Mine")" ] && [ "$(saved)" = False ] && pass "switch off: Keep mine (Esc) keeps the text, unsaved" || fail "switch off: after Esc the text is '$(text | tr '\n' '/')', saved $(saved)"
[ ! -d "$KEPT" ] || [ -z "$(ls "$KEPT")" ] && pass "switch off: no copy written" || fail "switch off: copies in $KEPT"
[ "$(cat "$F")" = "$(printf '# Note\n\nWritten elsewhere.')" ] && pass "the file keeps what the other program wrote" || fail "the file was written over"
end
