#!/bin/bash
# File > New from clipboard (Alt+Shift+N): a new untitled tab, shown, with the clipboard's text in it (its Markdown as
# written), in reading mode too; with no text on the clipboard a dialog says so and no tab is made. The file shown before
# is not touched. Before, there was no such command (Typedown 6829e3ef6, 9e4299ecb).
#
# Runs under Xvfb + xfwm4 in an isolated profile, in English: the clipboard set with xclip, Alt+Shift+N and Esc pressed
# with real keys (xdotool); the documents open, the one shown and their text through typedownctl (CTL, or build
# Typedown.Cli first), reading mode through typedownctl's view, the dialog seen on the screen (ImageMagick: the window
# dimmed under it), the file from disk. Needs Xvfb, xfwm4, xdotool, xclip, ImageMagick, python3.
#
#   [CTL=typedownctl] Tools/new-from-clipboard-check.sh [path to Typedown.Uno] [display number]
set -u
HERE=$(cd "$(dirname "$0")/.." && pwd)
UNO=${1:-$HERE/Typedown.Uno/bin/Debug/net9.0-desktop/Typedown.Uno}
D=${2:-89}
CTL=${CTL:-"${DOTNET:-$HOME/.dotnet/dotnet} $HERE/Typedown.Cli/bin/Debug/net9.0/typedownctl.dll"}
T=$(mktemp -d /tmp/typedown-new-from-clipboard.XXXXXX)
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
F=$T/docs/note.md
printf '# Note\n\nAlready here.\n' > "$F"
cp "$F" "$T/note.orig"
printf '{ "AllowLocalAutomation": true, "FileStartupAction": 0, "FolderStartupAction": 0, "Language": "en", "AutoSave": false }' > "$T/data/Typedown.Uno/settings.json"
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
"$UNO" "$F" > "$LOG" 2>&1 & APP=$!
for _ in $(seq 1 60); do [ -S "$SOCK" ] && break; sleep 0.5; done
count() { ctl documents 2>/dev/null | python3 -c 'import json,sys; print(len(json.load(sys.stdin)["documents"]))'; }
# The document shown, as "path|id".
shown() { ctl documents 2>/dev/null | python3 -c 'import json,sys; d=[d for d in json.load(sys.stdin)["documents"] if d["active"]]; print("%s|%s" % (d[0]["path"], d[0]["documentId"]) if d else "")'; }
text() { ctl get "$1" --latest --text | python3 -c 'import json,sys; sys.stdout.write(json.load(sys.stdin)["text"])'; }
until_ok '[ "$(count)" = 1 ]' 30 || { tail -30 "$LOG"; fail "no document through typedownctl (CTL built? the app up?)"; end; }
WID=$(ctl windows | python3 -c 'import json,sys; print(json.load(sys.stdin)["windows"][0]["windowId"])')
sleep 4
W=$(xdotool search --onlyvisible --name "Typedown" | tail -1); xdotool windowactivate --sync "$W" 2>/dev/null; sleep 0.5
xdotool mousemove 600 300 click 1; sleep 0.5

# 1. Text on the clipboard: Alt+Shift+N makes an untitled tab with it, shown.
CLIP=$(printf 'Pasted from **elsewhere**\n\n- one\n- two')
printf '%s' "$CLIP" | xclip -selection clipboard -i 2>/dev/null
xdotool key alt+shift+n
until_ok '[ "$(count)" = 2 ]' 8 && pass "Alt+Shift+N: a second document" || fail "Alt+Shift+N: $(count) document(s)"
S=$(shown); NEW=${S#*|}
[ "${S%%|*}" = "None" ] && pass "the new document is untitled and shown" || fail "the document shown is '${S%%|*}'"
until_ok '[ "$(text "$NEW")" = "$CLIP" ]' 8 && pass "the new document has the clipboard's text" || fail "the new document's text is '$(text "$NEW" | tr '\n' '/')'"

# 2. Reading mode: the new tab gets the text too (the page takes that paste and no other there).
ctl view "$WID" --mode reading >/dev/null
sleep 1.5
CLIP2=$(printf 'Read mode copy\n\nsecond line')
printf '%s' "$CLIP2" | xclip -selection clipboard -i 2>/dev/null
xdotool key alt+shift+n
until_ok '[ "$(count)" = 3 ]' 8 && pass "in reading mode Alt+Shift+N makes a third document" || fail "in reading mode: $(count) document(s)"
S=$(shown); NEW2=${S#*|}
until_ok '[ "$(text "$NEW2")" = "$CLIP2" ]' 8 && pass "in reading mode the new document has the clipboard's text" || fail "in reading mode the new document's text is '$(text "$NEW2" | tr '\n' '/')'"
ctl view "$WID" --mode visual >/dev/null
sleep 1.5

# 3. No text on the clipboard: a dialog says so (the window dimmed under it), no tab; Esc closes it.
printf '' | xclip -selection clipboard -i 2>/dev/null
import -window root -crop 400x200+300+300 +repage "$T/before.png" 2>/dev/null
xdotool key alt+shift+n; sleep 2
import -window root -crop 400x200+300+300 +repage "$T/dialog.png" 2>/dev/null
AE=$(compare -metric AE "$T/before.png" "$T/dialog.png" null: 2>&1 | cut -d' ' -f1)
[ "${AE:-0}" -gt 5000 ] 2>/dev/null && pass "no text: a dialog over the window ($AE pixels changed)" || fail "no text: no dialog seen ($AE pixels changed)"
grep -q "new from clipboard: no text on the clipboard; no tab made" "$LOG" && pass "the log says no tab was made" || fail "no 'no text' line in the log"
xdotool key Escape; sleep 1.5
[ "$(count)" = 3 ] && pass "no text: no tab made" || fail "no text: $(count) document(s)"
cmp -s "$F" "$T/note.orig" && pass "note.md untouched" || fail "note.md changed on disk"
end
