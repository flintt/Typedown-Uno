#!/bin/bash
# A clipboard held by another program that never answers: Ctrl+V pastes nothing and shows no error - the editor goes
# on taking keys at once - and Ctrl+C then puts the document's text on the clipboard. Before, WebKit's own paste waited
# for the owner with the page stopped: no typing, no copy, no automation for half a minute (Typedown d6df6d4d9 is the
# same on Windows, where it was an "OpenClipboard failed" dialog).
#
# Runs under Xvfb + xfwm4 in an isolated profile, in English: the clipboard taken by xclip, which is then stopped
# (SIGSTOP) so it holds the selection and answers nothing; Ctrl+V, letters, Ctrl+A and Ctrl+C typed with real keys
# (xdotool); the document's text through typedownctl (CTL, or build Typedown.Cli first) - a dialog over the document
# would have taken the letters -, the clipboard read with xclip, the app's log. Needs Xvfb, xfwm4, xdotool, xclip,
# python3.
#
#   [CTL=typedownctl] Tools/clipboard-held-check.sh [path to Typedown.Uno] [display number]
set -u
HERE=$(cd "$(dirname "$0")/.." && pwd)
UNO=${1:-$HERE/Typedown.Uno/bin/Debug/net9.0-desktop/Typedown.Uno}
D=${2:-91}
CTL=${CTL:-"${DOTNET:-$HOME/.dotnet/dotnet} $HERE/Typedown.Cli/bin/Debug/net9.0/typedownctl.dll"}
T=$(mktemp -d /tmp/typedown-clipboard-held.XXXXXX)
stop_app() {
  if [ -n "${APP:-}" ]; then kill "$APP" 2>/dev/null; for _ in $(seq 1 30); do kill -0 "$APP" 2>/dev/null || break; sleep 0.5; done; kill -9 "$APP" 2>/dev/null; fi
  APP=
}
cleanup() {
  # The stopped owner let go first, then the app, then the X server (see focus-after-dialog-check.sh).
  [ -n "${HOLDER:-}" ] && { kill -CONT "$HOLDER" 2>/dev/null; kill "$HOLDER" 2>/dev/null; }
  stop_app
  [ -n "${WM:-}" ] && kill "$WM" 2>/dev/null
  [ -n "${XV:-}" ] && kill "$XV" 2>/dev/null
  wait 2>/dev/null
  if [ "${ok:-0}" = 1 ]; then rm -rf "$T"; else echo "failure artifacts=$T"; fi
}
trap cleanup EXIT
mkdir -p "$T/home" "$T/data/Typedown.Uno" "$T/run" "$T/docs" && chmod 700 "$T/run"
F=$T/docs/note.md
printf '# Note\n\nSome text here.\n' > "$F"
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
ID=
for _ in $(seq 1 40); do
  ID=$(ctl documents 2>/dev/null | python3 -c 'import json,sys; print(json.load(sys.stdin)["documents"][0]["documentId"])' 2>/dev/null) && [ -n "$ID" ] && break
  sleep 0.5
done
[ -n "$ID" ] || { tail -30 "$LOG"; fail "no document through typedownctl (CTL built? the app up?)"; end; }
# The text, asked for 3 s at most: a page that does not answer is no text.
text() { timeout 3 $CTL --json --endpoint "$SOCK" get "$ID" --latest --text 2>/dev/null | python3 -c 'import json,sys; sys.stdout.write(json.load(sys.stdin)["text"])' 2>/dev/null; }
until_ok '[ "$(text)" = "$(cat "$T/note.orig")" ]' 20 || fail "the document did not show its text"
sleep 3
W=$(xdotool search --onlyvisible --name "Typedown" | tail -1); xdotool windowactivate --sync "$W" 2>/dev/null; sleep 0.5
xdotool mousemove 600 300 click 1; sleep 0.3; xdotool key ctrl+End; sleep 0.3

# The clipboard taken by another program, which then answers nothing.
printf 'held by another program' | xclip -selection clipboard -i -quiet >/dev/null 2>&1 & HOLDER=$!
sleep 1
kill -STOP "$HOLDER"

# 1. Ctrl+V: nothing pasted, no error; the letters typed straight after are in the document within a few seconds.
xdotool key ctrl+v; sleep 0.5
xdotool type --delay 60 ' after'
WANT=$(printf '# Note\n\nSome text here. after')
until_ok '[ "$(text)" = "$WANT" ]' 6 && pass "Ctrl+V with the clipboard held: no error, nothing pasted, the letters typed after it in the document" || fail "after Ctrl+V the text is '$(text | tr '\n' '/')' (the page held, or a dialog took the keys)"
until_ok 'grep -q "clipboard: its owner did not answer" "$LOG"' 5 && pass "the log says the clipboard's owner did not answer" || fail "no 'did not answer' line in the log"

# 2. Ctrl+A, Ctrl+C: the document's text on the clipboard, taken from the program that held it.
xdotool key ctrl+a; sleep 0.3; xdotool key ctrl+c; sleep 1.5
CLIP=$(timeout 5 xclip -selection clipboard -o 2>/dev/null)
echo "$CLIP" | grep -q "Some text here. after" && pass "Ctrl+C then puts the document's text on the clipboard" || fail "after Ctrl+C the clipboard has '$(echo "$CLIP" | head -c 80)'"
! grep -qiE "unhandled|exception" "$LOG" && pass "no exception in the log" || fail "the log has an exception: $(grep -iE 'unhandled|exception' "$LOG" | head -2)"
cmp -s "$F" "$T/note.orig" && pass "the file untouched (nothing saved)" || fail "the file changed on disk"
end
