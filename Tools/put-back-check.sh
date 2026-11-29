#!/bin/bash
# A file this window saved, found on disk holding an earlier save's text (not the last), is asked about as put back:
# the text here stays, Enter or Escape keeps it and writes it to the file at once, "Use the older version" shows the
# disk text with the newer one a Ctrl+Z away. A sync folder does this (Synology Drive wrote the NAS's older copy over
# a just-saved file); a saved document was reloaded with no question and the last words were gone. An ordinary
# external change (a text the app never wrote) of a saved document still reloads as before, with no such question.
#
# Runs under Xvfb + xfwm4 in an isolated profile (automatic saving off, so only Ctrl+S and the answer write), types,
# saves and answers the dialog with real keys, reads the editor through typedownctl (CTL, or build Typedown.Cli
# first) and the file from disk. Needs Xvfb, xfwm4, xdotool, ImageMagick, python3.
#
#   [CTL=typedownctl] Tools/put-back-check.sh [path to Typedown.Uno] [display number]
set -u
HERE=$(cd "$(dirname "$0")/.." && pwd)
UNO=${1:-$HERE/Typedown.Uno/bin/Debug/net9.0-desktop/Typedown.Uno}
D=${2:-69}
CTL=${CTL:-"${DOTNET:-$HOME/.dotnet/dotnet} $HERE/Typedown.Cli/bin/Debug/net9.0/typedownctl.dll"}
T=$(mktemp -d /tmp/typedown-put-back.XXXXXX)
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
printf '{ "AllowLocalAutomation": true, "FileStartupAction": 2, "Language": "en", "AutoSave": false }' > "$T/data/Typedown.Uno/settings.json"
F=$T/docs/notes.md
printf '# Notes\n\nOne' > "$F"
Xvfb ":$D" -screen 0 1200x800x24 >/dev/null 2>&1 & XV=$!
sleep 1
DISPLAY=":$D" xfwm4 >/dev/null 2>&1 & WM=$!
sleep 1
export DOTNET_ROOT=${DOTNET_ROOT:-/root/.dotnet} HOME=$T/home XDG_DATA_HOME=$T/data XDG_RUNTIME_DIR=$T/run XDG_CONFIG_HOME=$T/home/.config DISPLAY=":$D"
"$UNO" "$F" > "$T/app.log" 2>&1 & APP=$!
SOCK=$T/run/typedown/automation.v1.sock
for _ in $(seq 1 60); do [ -S "$SOCK" ] && break; sleep 0.5; done
ctl() { $CTL --json --endpoint "$SOCK" "$@"; }
ok=1; pass() { echo "PASS $1"; }; fail() { echo "FAIL $1"; ok=0; }
end() { echo "OVERALL $([ $ok = 1 ] && echo PASS || echo FAIL)"; [ $ok = 1 ]; exit; }
ID=
for _ in $(seq 1 40); do
  ID=$(ctl documents 2>/dev/null | python3 -c 'import json,sys; print(json.load(sys.stdin)["documents"][0]["documentId"])' 2>/dev/null) && [ -n "$ID" ] && break
  sleep 0.5
done
[ -n "$ID" ] || { tail -30 "$T/app.log"; fail "no document through typedownctl (CTL built? the app up?)"; end; }
# What the editor holds, newlines as |, and whether it is saved.
text() { ctl get "$ID" --latest --text | python3 -c 'import json,sys; print(json.load(sys.stdin)["text"].replace("\n","|"))'; }
saved() { ctl documents | python3 -c 'import json,sys; print(str(json.load(sys.stdin)["documents"][0]["saved"]).lower())'; }
disk() { tr '\n' '|' < "$F"; }
# Waits up to $2 seconds for the command in $1 to succeed.
until_ok() { local n=$(( ${2:-10} * 4 )); for _ in $(seq 1 $n); do eval "$1" && return 0; sleep 0.25; done; return 1; }
# Writes the text the way a sync client does: another file renamed over this one.
put() { printf '%s' "$1" > "$T/docs/.sync.tmp" && mv -f "$T/docs/.sync.tmp" "$F"; }
asked() { grep -c 'put back by something else' "$T/app.log"; }
shot() { import -window root "$T/$1.png" 2>/dev/null; }
changed() { [ "$(compare -metric AE "$T/$1.png" "$T/$2.png" null: 2>&1 | cut -d' ' -f1 | cut -d. -f1)" -gt 5000 ]; }
for _ in $(seq 1 40); do [ "$(text 2>/dev/null)" = '# Notes||One' ] && break; sleep 0.5; done
sleep 2
W=$(xdotool search --onlyvisible --name "Typedown" | tail -1); xdotool windowactivate --sync "$W" 2>/dev/null; sleep 0.5
xdotool mousemove 350 300 click 1; sleep 0.5; xdotool key ctrl+End
# Two saves: "One two" (the earlier one), then "One two three" (the last).
V2='# Notes||One two' V3='# Notes||One two three'
xdotool type --clearmodifiers ' two'; until_ok '[ "$(text)" = "$V2" ]' 10
xdotool key ctrl+s; until_ok '[ "$(disk)" = "$V2" ]' 10 || { fail "Ctrl+S did not write the first save (disk: $(disk))"; end; }
xdotool type --clearmodifiers ' three'; until_ok '[ "$(text)" = "$V3" ]' 10
xdotool key ctrl+s; until_ok '[ "$(disk)" = "$V3" ] && [ "$(saved)" = true ]' 10 || { fail "Ctrl+S did not write the second save (disk: $(disk))"; end; }
pass "two saves by Ctrl+S: $(disk)"
OLD=$(printf '# Notes\n\nOne two')

# 1. Put back, answered with Enter: the text here kept, and written to the file at once.
shot before; a0=$(asked)
put "$OLD"
until_ok '[ "$(asked)" -gt "$a0" ]' 8 && pass "the put-back file is asked about as such" || fail "no put-back question (editor: $(text))"
sleep 1.5; shot dialog
changed before dialog && pass "a dialog is shown" || fail "nothing is shown on the screen"
[ "$(text)" = "$V3" ] && pass "the editor keeps the newer text while it asks" || fail "the editor took the older text without an answer: $(text)"
xdotool key Return
until_ok '[ "$(disk)" = "$V3" ]' 5 && pass "Enter keeps the current text and writes it to the file at once" || fail "after Enter the file holds $(disk)"
[ "$(text)" = "$V3" ] && [ "$(saved)" = true ] && pass "the editor holds the newer text, saved" || fail "after Enter the editor holds $(text), saved $(saved)"

# 2. Put back again, answered with Escape: the same.
sleep 1; a0=$(asked)
put "$OLD"
until_ok '[ "$(asked)" -gt "$a0" ]' 8 && pass "put back again: asked again" || fail "no question the second time (editor: $(text))"
sleep 1.5
xdotool key Escape
until_ok '[ "$(disk)" = "$V3" ]' 5 && pass "Escape keeps the current text and writes it to the file at once" || fail "after Escape the file holds $(disk)"
[ "$(text)" = "$V3" ] && pass "the editor holds the newer text" || fail "after Escape the editor holds $(text)"

# 3. Put back a third time, "Use the older version" (the other button: Shift+Tab from the default one, then Space).
sleep 1; a0=$(asked)
put "$OLD"
until_ok '[ "$(asked)" -gt "$a0" ]' 8 && pass "put back a third time: asked" || fail "no question the third time (editor: $(text))"
sleep 1.5
xdotool key shift+Tab; sleep 0.3; xdotool key space
until_ok '[ "$(text)" = "$V2" ]' 5 && pass "\"Use the older version\" shows the disk text" || fail "after \"Use the older version\" the editor holds $(text)"
sleep 1
[ "$(disk)" = "$V2" ] && [ "$(saved)" = true ] && pass "the file is left as it was, the document saved" || fail "the file holds $(disk), saved $(saved)"
xdotool mousemove 350 300 click 1; sleep 0.5
xdotool key ctrl+z
until_ok '[ "$(text)" = "$V3" ]' 5 && pass "Ctrl+Z brings the newer text back" || fail "after Ctrl+Z the editor holds $(text)"
[ "$(saved)" = false ] && pass "and the document is unsaved" || fail "after Ctrl+Z the document says saved"
xdotool key ctrl+s; until_ok '[ "$(disk)" = "$V3" ]' 5 && pass "Ctrl+S writes it back" || fail "after Ctrl+S the file holds $(disk)"

# 4. Control: a text this window never wrote, the document saved - reloaded without a question, as before.
sleep 1; a0=$(asked)
put "$(printf '# Notes\n\nEdited elsewhere')"
until_ok '[ "$(text)" = "# Notes||Edited elsewhere" ]' 8 && pass "an ordinary external change is reloaded" || fail "an ordinary external change was not reloaded: $(text)"
sleep 1.5
[ "$(asked)" = "$a0" ] && pass "with no put-back question" || fail "an ordinary external change was asked about as put back"
[ "$(saved)" = true ] && [ "$(disk)" = '# Notes||Edited elsewhere' ] && pass "the document is saved, the file untouched" || fail "after the ordinary change: saved $(saved), file $(disk)"
xdotool type --clearmodifiers 'Z'; until_ok 'case "$(text)" in *Z*) true;; *) false;; esac' 5 && pass "the keyboard is the editor's: no dialog in the way" || fail "a letter typed did not reach the editor: $(text)"
end
