#!/bin/bash
# A save by hand of a file whose encoding could not be read exactly (bytes no encoding reads whole, shown as U+FFFD)
# asks first: "Save as UTF-8?". Cancel, the default (Escape, Enter), writes nothing - the file keeps its bytes, the
# document stays unsaved with what was typed; the automation API's save is refused with the reason
# (encoding_not_exact), no dialog; "Save as UTF-8" writes the text as shown as UTF-8, and the next Ctrl+S asks nothing.
# Ctrl+S wrote the replacement characters over the file's bytes for good, without a word (Typedown 89fa343f6, R07).
#
# Runs under Xvfb + xfwm4 in an isolated profile, in English, automatic saving off (only Ctrl+S and the answer write):
# the text typed, Ctrl+S and the dialog answered with real keys; the document read through typedownctl (CTL, or build
# Typedown.Cli first), the bytes from disk, the dialog seen on the screen. Needs Xvfb, xfwm4, xdotool, ImageMagick,
# python3.
#
#   [CTL=typedownctl] Tools/lossy-save-check.sh [path to Typedown.Uno] [display number]
set -u
HERE=$(cd "$(dirname "$0")/.." && pwd)
UNO=${1:-$HERE/Typedown.Uno/bin/Debug/net9.0-desktop/Typedown.Uno}
D=${2:-74}
CTL=${CTL:-"${DOTNET:-$HOME/.dotnet/dotnet} $HERE/Typedown.Cli/bin/Debug/net9.0/typedownctl.dll"}
T=$(mktemp -d /tmp/typedown-lossy-save.XXXXXX)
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
printf '{ "AllowLocalAutomation": true, "FileStartupAction": 0, "FolderStartupAction": 0, "Language": "en", "AutoSave": false }' > "$T/data/Typedown.Uno/settings.json"
F=$T/docs/notes.md
# Typedown's SB08 bytes: 0x81 before a space is no GBK character, 0x81 and 0x9D none in Windows-1252, nor UTF-8.
python3 -c 'import sys; open(sys.argv[1],"wb").write(b"# Notes\n\nSome text \x81\x20\x9d\x81 here.\n")' "$F"
cp "$F" "$T/notes.orig"
Xvfb ":$D" -screen 0 1200x800x24 >/dev/null 2>&1 & XV=$!
sleep 1
DISPLAY=":$D" xfwm4 >/dev/null 2>&1 & WM=$!
sleep 1
export DOTNET_ROOT=${DOTNET_ROOT:-/root/.dotnet} HOME=$T/home XDG_DATA_HOME=$T/data XDG_RUNTIME_DIR=$T/run XDG_CONFIG_HOME=$T/home/.config DISPLAY=":$D" LANG=en_US.UTF-8 LC_ALL=en_US.UTF-8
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
text() { ctl get "$ID" --latest --text | python3 -c 'import json,sys; print(json.load(sys.stdin)["text"].rstrip("\n").replace("\n","|"))'; }
saved() { ctl documents | python3 -c 'import json,sys; print(str(json.load(sys.stdin)["documents"][0]["saved"]).lower())'; }
same() { cmp -s "$F" "$T/notes.orig"; }
# The file strictly as UTF-8 (an error if it is not), line breaks as |.
utf8() { python3 -c 'import sys; print(open(sys.argv[1],"rb").read().decode("utf-8").rstrip("\n").replace("\n","|"))' "$F" 2>/dev/null || echo "(not UTF-8)"; }
until_ok() { local n=$(( ${2:-10} * 4 )); for _ in $(seq 1 $n); do eval "$1" && return 0; sleep 0.25; done; return 1; }
shot() { import -window root "$T/$1.png" 2>/dev/null; }
changed() { [ "$(compare -metric AE "$T/$1.png" "$T/$2.png" null: 2>&1 | cut -d' ' -f1 | cut -d. -f1)" -gt 5000 ]; }
cancelled() { grep -c 'not read exactly; the reader cancelled' "$T/app.log"; }
until_ok 'case "$(text 2>/dev/null)" in "# Notes||Some text "*) true;; *) false;; esac' 20 || { fail "the document did not show: $(text)"; end; }
SHOWN=$(text)
case "$SHOWN" in *$'\xef\xbf\xbd'*) pass "the file is read with a loss: $SHOWN";; *) fail "the file was read exactly? $SHOWN";; esac
sleep 2
W=$(xdotool search --onlyvisible --name "Typedown" | tail -1); xdotool windowactivate --sync "$W" 2>/dev/null; sleep 0.5
xdotool mousemove 600 400 click 1; sleep 0.5; xdotool key ctrl+End; sleep 0.3
xdotool type --clearmodifiers ' Q'
until_ok '[ "$(text)" = "$SHOWN Q" ]' 10 || fail "typed ' Q' did not reach the document: $(text)"

# 1. Ctrl+S asks; Escape cancels: nothing written, the document unsaved with what was typed.
shot before
xdotool key ctrl+s; sleep 2; shot asked
changed before asked && pass "Ctrl+S shows a dialog" || fail "Ctrl+S showed nothing"
same && pass "nothing written while it asks" || fail "Ctrl+S wrote the file: $(od -An -tx1 "$F" | head -2 | tr -s ' ')"
c0=$(cancelled)
xdotool key Escape
until_ok '[ "$(cancelled)" -gt "$c0" ]' 5 && pass "Escape cancels (the log says nothing was written)" || fail "no cancel in the log after Escape"
sleep 1
same && pass "Escape: the file keeps its bytes" || fail "after Escape the file was written: $(od -An -tx1 "$F" | head -2 | tr -s ' ')"
[ "$(saved)" = false ] && [ "$(text)" = "$SHOWN Q" ] && pass "Escape: the document stays unsaved, with what was typed" || fail "after Escape: saved $(saved), text $(text)"

# 2. Ctrl+S again, Enter: the default is Cancel too - asked again, nothing remembered.
c0=$(cancelled)
xdotool key ctrl+s; sleep 2; xdotool key Return
until_ok '[ "$(cancelled)" -gt "$c0" ]' 5 && pass "asked again, Enter cancels (the default)" || fail "no cancel in the log after Enter"
sleep 1
same && [ "$(saved)" = false ] && pass "Enter: the file keeps its bytes, the document unsaved" || fail "after Enter: saved $(saved), file $(od -An -tx1 "$F" | head -2 | tr -s ' ')"

# 3. The automation API's save: refused with the reason, no dialog, nothing written.
shot before-api
R=$(ctl save "$ID" 2>/dev/null)
python3 -c 'import json,sys; e=json.loads(sys.argv[1]).get("error") or {}; d=e.get("data") or {}; sys.exit(0 if d.get("kind")=="save_failed" and d.get("reason")=="encoding_not_exact" else 1)' "$R" \
  && pass "the API's save is refused: save_failed, encoding_not_exact" || fail "the API's save answered: $R"
sleep 1.5; shot after-api
changed before-api after-api && fail "the API's save showed something on the screen" || pass "the API's save shows no dialog"
same && pass "the API's save wrote nothing" || fail "the API's save wrote the file"

# 4. Ctrl+S, "Save as UTF-8" (the other button: Shift+Tab from the default one, then Space): the text as shown, as UTF-8.
xdotool mousemove 600 400 click 1; sleep 0.5
xdotool key ctrl+s; sleep 2; xdotool key shift+Tab; sleep 0.3; xdotool key space
until_ok '! same' 5 && pass "\"Save as UTF-8\" writes the file" || fail "\"Save as UTF-8\" wrote nothing"
until_ok '[ "$(utf8)" = "$SHOWN Q" ]' 5 && pass "the file is UTF-8, the text as shown: $(utf8)" || fail "the file holds $(utf8) (expected $SHOWN Q)"
python3 -c 'import sys; sys.exit(0 if open(sys.argv[1],"rb").read()[:3]!=b"\xef\xbb\xbf" else 1)' "$F" && pass "no byte order mark" || fail "a byte order mark was written"
until_ok '[ "$(saved)" = true ]' 5 && pass "the document is saved" || fail "after Save as UTF-8 the document is unsaved"

# 5. Read exactly from then on: the next Ctrl+S writes without a question.
xdotool mousemove 600 400 click 1; sleep 0.5; xdotool key ctrl+End; xdotool type --clearmodifiers 'R'
until_ok '[ "$(text)" = "$SHOWN QR" ]' 5 || fail "typed R did not reach the document: $(text)"
shot before-plain
xdotool key ctrl+s
until_ok '[ "$(utf8)" = "$SHOWN QR" ]' 5 && pass "the next Ctrl+S writes at once" || fail "the next Ctrl+S: the file holds $(utf8)"
sleep 1; [ "$(saved)" = true ] && pass "and asks nothing: the document saved" || fail "the next Ctrl+S left the document unsaved (asked again?)"
end
