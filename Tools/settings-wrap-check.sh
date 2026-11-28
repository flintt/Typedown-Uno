#!/bin/bash
# Settings: a switch's description wraps in its row and nothing is cut off at the dialog's right edge - the "Foldable
# <details> blocks" description (two lines) and the others on Settings > Editor, in the window as it opens and in a
# window narrower than the dialog was (720x600). Before, the dialog kept a fixed 840 px layout: in a narrower window it was
# cut at the window's edge, the switches gone and every description cut off at the end; and General's theme folder row
# squeezed its label to nothing and cut off its last button.
#
# Runs under Xvfb + xfwm4 in an isolated profile, in English (a 1200x800 screen): Ctrl+, and the category clicked, the
# page scrolled with the wheel, the window resized with xdotool - real input; on the screen (ImageMagick): the switches'
# accent colour inside the window, no text in a strip just inside the dialog's right edge, and the Foldable description's
# lines. Needs Xvfb, xfwm4, xdotool, ImageMagick, python3.
#
#   Tools/settings-wrap-check.sh [path to Typedown.Uno] [display number]
set -u
HERE=$(cd "$(dirname "$0")/.." && pwd)
UNO=${1:-$HERE/Typedown.Uno/bin/Debug/net9.0-desktop/Typedown.Uno}
D=${2:-80}
T=$(mktemp -d /tmp/typedown-settings-wrap.XXXXXX)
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
printf '{ "FileStartupAction": 0, "FolderStartupAction": 0, "Language": "en", "AutoSave": false }' > "$T/data/Typedown.Uno/settings.json"
F=$T/docs/note.md
printf '# Note\n\nSome text.\n' > "$F"
Xvfb ":$D" -screen 0 1200x800x24 >/dev/null 2>&1 & XV=$!
sleep 1
DISPLAY=":$D" xfwm4 >/dev/null 2>&1 & WM=$!
sleep 1
export DOTNET_ROOT=${DOTNET_ROOT:-/root/.dotnet} HOME=$T/home XDG_DATA_HOME=$T/data XDG_RUNTIME_DIR=$T/run XDG_CONFIG_HOME=$T/home/.config DISPLAY=":$D" LANG=en_US.UTF-8 LC_ALL=en_US.UTF-8
ok=1; pass() { echo "PASS $1"; }; fail() { echo "FAIL $1"; ok=0; }
end() { echo "OVERALL $([ $ok = 1 ] && echo PASS || echo FAIL)"; [ $ok = 1 ]; exit; }
start() {
  "$UNO" "$F" > "$T/$1.log" 2>&1 & APP=$!
  for _ in $(seq 1 60); do W=$(xdotool search --onlyvisible --name "Typedown" 2>/dev/null | tail -1); [ -n "$W" ] && break; sleep 0.5; done
  [ -n "$W" ] || { fail "no window"; end; }
  sleep 12; xdotool windowactivate --sync "$W" 2>/dev/null; sleep 0.5
}
# Settings > Editor, scrolled down by $1 wheel notches.
editor_page() {
  xdotool key ctrl+comma; sleep 3
  xdotool mousemove 150 193; sleep 0.3; xdotool click 1; sleep 2
  xdotool mousemove 450 400; for _ in $(seq 1 "$1"); do xdotool click 5; sleep 0.4; done; sleep 1
}
shot() { import -window root "$T/$1.png" 2>/dev/null; }
# Pixels of the switches' accent colour (on) in $2 (WxH+X+Y) of shot $1.
accent() { convert "$T/$1.png" -crop "$2" +repage -fx '(b - r > 0.35 && b > 0.5) ? 1 : 0' -format '%[fx:round(mean*w*h)]' info: 2>/dev/null; }
# Pixels of text (dark) in $2 of shot $1.
dark() { convert "$T/$1.png" -crop "$2" +repage -colorspace gray -threshold 75% -negate -format '%[fx:round(mean*w*h)]' info: 2>/dev/null; }
# The lines of text between $2 and $3 down the screen in shot $1, from the rows' left to the switches ($4 px wide).
desc_lines() {
  convert "$T/$1.png" -crop "${4:-560}x$(($3 - $2))+225+$2" +repage -colorspace gray -threshold 80% -negate -resize "1x$(($3 - $2))!" -depth 8 txt:- 2>/dev/null \
    | python3 -c '
import re, sys
rows = [int(m.group(1)) for m in (re.search(r"gray\((\d+)", l) for l in sys.stdin) if m]
# A line of text: rows with ink, gaps of two rows or less inside it (the accents and descenders of a line).
bands, gap = 0, 99
for v in rows:
    if v > 2:
        if gap > 2: bands += 1
        gap = 0
    else:
        gap += 1
print(bands)'
}

# 1. The window as it opens (1033x673 on this screen): the dialog's 840 px layout; Foldable's description on two lines.
start first
editor_page 7
shot wide
a=$(accent wide 650x460+280+95); [ "$a" -gt 300 ] && pass "as it opens: the switches shown ($a accent pixels)" || fail "as it opens: $a accent pixels where the switches are"
t=$(dark wide 14x460+948+95); [ "$t" = 0 ] && pass "as it opens: nothing drawn at the dialog's right edge" || fail "as it opens: $t dark pixels at the dialog's right edge (cut off)"
l=$(desc_lines wide 232 268); [ "$l" = 2 ] && pass "as it opens: the Foldable <details> blocks description on two lines under its label" || fail "as it opens: the Foldable description on $l lines (two)"
xdotool key Escape; sleep 1

# 2. A window narrower than the dialog was: the rows narrower, the descriptions wrapped in them, the switches in the window.
xdotool windowsize "$W" 720 600; sleep 2
editor_page 7
shot narrow
a=$(accent narrow 470x460+220+95); [ "$a" -gt 300 ] && pass "720 px wide: the switches shown inside the window ($a accent pixels)" || fail "720 px wide: $a accent pixels - the switches cut off"
t=$(dark narrow 14x460+699+95); [ "$t" = 0 ] && pass "720 px wide: nothing cut off at the dialog's right edge" || fail "720 px wide: $t dark pixels at the right edge (text cut off)"
l=$(desc_lines narrow 232 268 390); [ "$l" = 2 ] && pass "720 px wide: the Foldable description on two lines left of its switch" || fail "720 px wide: the Foldable description on $l lines left of its switch (two)"
xdotool key Escape; sleep 1

# 3. General's theme folder row in the narrow window: its buttons inside the dialog.
xdotool key ctrl+comma; sleep 2.5
shot general
t=$(dark general 14x460+699+95); [ "$t" = 0 ] && pass "720 px wide, General: nothing cut off at the right edge (the theme folder's buttons under it)" || fail "720 px wide, General: $t dark pixels at the right edge"
xdotool key Escape; sleep 1
end
