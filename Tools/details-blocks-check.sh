#!/bin/bash
# With Settings > Editor > Foldable <details> blocks on (the default) a <details> block is drawn as one block that a
# click opens and closes, and with it off as an HTML block, the Markdown in it on its own; the switch redraws at once.
# On, the block with its summary and the Markdown in it is drawn closed: only the summary shows, a click on it opens
# the block and another on its arrow closes it, the document left saved and the file as it was. Turned off in the
# settings dialog, the document shown is drawn again at once as CommonMark has it - the <details> lines an HTML block,
# the list in it shown on its own - and the setting is kept: started again, the document is drawn so from the start;
# turned on again, folded again. The page always drew them foldable: Uno never sent the option, and there was no
# setting (Typedown 82d086cc7).
#
# Runs under Xvfb + xfwm4 in an isolated profile, in English: real clicks on the summary and in the settings dialog
# (Ctrl+, then Editor, the switch, Close - where they are drawn in a 1200x800 screen); how far down the editor's text
# goes measured on the screen (ImageMagick's trim of the editor's area), the setting from settings.json, the document
# through typedownctl (CTL, or build Typedown.Cli first) and the file from disk. Needs Xvfb, xfwm4, xdotool,
# ImageMagick, python3.
#
#   [CTL=typedownctl] Tools/details-blocks-check.sh [path to Typedown.Uno] [display number]
set -u
HERE=$(cd "$(dirname "$0")/.." && pwd)
UNO=${1:-$HERE/Typedown.Uno/bin/Debug/net9.0-desktop/Typedown.Uno}
D=${2:-75}
CTL=${CTL:-"${DOTNET:-$HOME/.dotnet/dotnet} $HERE/Typedown.Cli/bin/Debug/net9.0/typedownctl.dll"}
T=$(mktemp -d /tmp/typedown-details-blocks.XXXXXX)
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
F=$T/docs/answers.md
printf '# Details\n\n<details>\n<summary>Answer</summary>\n\n- one\n- two\n- three\n- four\n- five\n- six\n- seven\n- eight\n\n</details>\n\nThe end.\n' > "$F"
cp "$F" "$T/answers.orig"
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
ID=
start() { # $1: log name
  rm -f "$SOCK"
  "$UNO" "$F" > "$T/$1.log" 2>&1 & APP=$!
  for _ in $(seq 1 60); do [ -S "$SOCK" ] && break; sleep 0.5; done
  ID=
  for _ in $(seq 1 40); do
    ID=$(ctl documents 2>/dev/null | python3 -c 'import json,sys; print(json.load(sys.stdin)["documents"][0]["documentId"])' 2>/dev/null) && [ -n "$ID" ] && break
    sleep 0.5
  done
  [ -n "$ID" ] || { tail -30 "$T/$1.log"; fail "no document through typedownctl (CTL built? the app up?)"; end; }
  until_ok '[ "$(text 2>/dev/null)" = "$(cat "$T/answers.orig")" ]' 20 || fail "the document did not show its text: $(text | head -3)"
  sleep 3
  W=$(xdotool search --onlyvisible --name "Typedown" | tail -1); xdotool windowactivate --sync "$W" 2>/dev/null; sleep 0.5
}
text() { ctl get "$ID" --latest --text | python3 -c 'import json,sys; sys.stdout.write(json.load(sys.stdin)["text"])'; }
saved() { ctl documents | python3 -c 'import json,sys; print(str(json.load(sys.stdin)["documents"][0]["saved"]).lower())'; }
untouched() { cmp -s "$F" "$T/answers.orig" && [ "$(saved)" = true ] && [ "$(text)" = "$(cat "$T/answers.orig")" ]; }
# How far down the editor's text is drawn, in pixels from the top of its area (the window's menu bar to its status bar).
n=0
bottom() {
  n=$((n + 1)); import -window root "$T/shot$n.png" 2>/dev/null
  convert "$T/shot$n.png" -crop 980x565+20+75 +repage -fuzz 10% -trim -format '%@' info: 2>/dev/null | python3 -c 'import re,sys; m=re.match(r"(\d+)x(\d+)\+(\d+)\+(\d+)", sys.stdin.read()); print(int(m.group(2))+int(m.group(4)) if m else 0)'
}
setting() { python3 -c 'import json,sys; print(str(json.load(open(sys.argv[1])).get("DetailsBlocks","absent")).lower())' "$SET" 2>/dev/null; }
# Settings > Editor > Foldable <details> blocks, clicked; then Close.
flip() {
  xdotool key ctrl+comma; sleep 2
  xdotool mousemove 128 193 click 1; sleep 1.5
  xdotool mousemove 890 575 click 1; sleep 1
  xdotool mousemove 730 627 click 1; sleep 2.5
}
FOLDED_MAX=160 SHOWN_MIN=280

# 1. On by default: drawn closed, a click on the summary opens it, one on its arrow closes it; nothing changes in the text.
start first
b=$(bottom); [ "$b" -gt 20 ] && [ "$b" -lt $FOLDED_MAX ] && pass "on by default: the block drawn closed, the list in it hidden (text down to $b px)" || fail "on by default: text down to $b px (folded: under $FOLDED_MAX)"
xdotool mousemove 109 175 click 1; sleep 1.5
b=$(bottom); [ "$b" -gt $SHOWN_MIN ] && pass "a click on the summary opens it (down to $b px)" || fail "a click on the summary: down to $b px"
xdotool mousemove 64 175 click 1; sleep 1.5
b=$(bottom); [ "$b" -lt $FOLDED_MAX ] && pass "a click on its arrow closes it (down to $b px)" || fail "a click on its arrow: down to $b px"
untouched && pass "opened and closed: the document saved, the text and the file as they were" || fail "opening and closing changed something: saved $(saved)"

# 2. Turned off in the settings dialog: drawn again at once as an HTML block, the list in it on its own; kept.
flip
until_ok '[ "$(setting)" = false ]' 5 && pass "the switch turns the setting off (settings.json)" || fail "settings.json says DetailsBlocks $(setting)"
b=$(bottom); [ "$b" -gt $SHOWN_MIN ] && pass "turned off: drawn again as HTML, the list shown with no click (down to $b px)" || fail "turned off: down to $b px (the list not shown)"
untouched && pass "drawn again: the document saved, the text and the file as they were" || fail "drawing again changed something: saved $(saved)"

# 3. Started again with it off: drawn as HTML from the start; turned on again: folded again.
stop_app; sleep 1
start second
b=$(bottom); [ "$b" -gt $SHOWN_MIN ] && pass "started again with it off: drawn as HTML (down to $b px)" || fail "started again with it off: down to $b px"
flip
until_ok '[ "$(setting)" = true ]' 5 && pass "the switch turns it on again" || fail "settings.json says DetailsBlocks $(setting)"
b=$(bottom); [ "$b" -gt 20 ] && [ "$b" -lt $FOLDED_MAX ] && pass "turned on again: drawn closed again (down to $b px)" || fail "turned on again: down to $b px"
untouched && pass "the document saved, the text and the file as they were" || fail "at the end: saved $(saved)"
end
