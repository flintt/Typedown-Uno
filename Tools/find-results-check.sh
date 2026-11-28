#!/bin/bash
# The find results list (Typedown's FindResultsOpen / FindResults / FindActivate): the find bar's search, its list opened
# by the bar's list button, shows one entry for every match in the side pane; a click on the third entry selects the third
# match in the document - Edit > Cut then takes out that word and no other - and Ctrl+Z puts it back. Typing another
# search in the bar lists its matches instead. In Uno since the find bar was ported; the page of Typedown v1.4.4 adds
# FindHold, which goes to the log.
#
# Runs under Xvfb + xfwm4 in an isolated profile, in English (a 1200x800 screen): Ctrl+F and the words typed with real
# keys, the bar's list button, the entry and the Edit menu clicked where they are drawn; the entries counted on the screen
# (the lines of text in the list, ImageMagick); the document through typedownctl (CTL, or build Typedown.Cli first) and
# the file from disk. Needs Xvfb, xfwm4, xdotool, ImageMagick, python3.
#
#   [CTL=typedownctl] Tools/find-results-check.sh [path to Typedown.Uno] [display number]
set -u
HERE=$(cd "$(dirname "$0")/.." && pwd)
UNO=${1:-$HERE/Typedown.Uno/bin/Debug/net9.0-desktop/Typedown.Uno}
D=${2:-79}
CTL=${CTL:-"${DOTNET:-$HOME/.dotnet/dotnet} $HERE/Typedown.Cli/bin/Debug/net9.0/typedownctl.dll"}
T=$(mktemp -d /tmp/typedown-find-results.XXXXXX)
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
printf '{ "AllowLocalAutomation": true, "FileStartupAction": 0, "FolderStartupAction": 0, "Language": "en", "AutoSave": false, "SidePaneOpen": true, "SidePanePage": 1 }' > "$SET"
F=$T/docs/fruit.md
printf '# Fruit\n\nAn apple one.\n\nA pear.\n\nAn apple two.\n\nA plum.\n\nSome apple three.\n\nThe end.\n' > "$F"
cp "$F" "$T/fruit.orig"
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
ID= LOG=$T/app.log
rm -f "$SOCK"
"$UNO" "$F" > "$LOG" 2>&1 & APP=$!
for _ in $(seq 1 60); do [ -S "$SOCK" ] && break; sleep 0.5; done
for _ in $(seq 1 40); do
  ID=$(ctl documents 2>/dev/null | python3 -c 'import json,sys; print(json.load(sys.stdin)["documents"][0]["documentId"])' 2>/dev/null) && [ -n "$ID" ] && break
  sleep 0.5
done
[ -n "$ID" ] || { tail -30 "$LOG"; fail "no document through typedownctl (CTL built? the app up?)"; end; }
text() { ctl get "$ID" --latest --text | python3 -c 'import json,sys; sys.stdout.write(json.load(sys.stdin)["text"])'; }
original() { [ "$(text)" = "$(cat "$T/fruit.orig")" ]; }
until_ok 'original 2>/dev/null' 20 || fail "the document did not show its text: $(text | head -3)"
sleep 3
W=$(xdotool search --onlyvisible --name "Typedown" | tail -1); xdotool windowactivate --sync "$W" 2>/dev/null; sleep 0.5
# The entries in the list: the lines of text drawn in the side pane under its status line (an entry is two: its number
# and its line of the document), from a screenshot.
# The list: its first entry 150 px down the screen, 45 px an entry.
LIST_TOP=150 ENTRY=45
entries() { # $1: the screenshot's name
  local n=$1; import -window root "$T/list$n.png" 2>/dev/null
  convert "$T/list$n.png" -crop 250x480+8+150 +repage -colorspace gray -threshold 70% -negate -resize '1x480!' -depth 8 txt:- 2>/dev/null \
    | python3 -c '
import re, sys
rows = [int(m.group(1)) for m in (re.search(r"gray\((\d+)", l) for l in sys.stdin) if m]
bands, inside = 0, False
for v in rows:
    if v > 4 and not inside: bands += 1
    inside = v > 4
print(bands // 2)'
}

# 1. The bar's search, its list opened: an entry for each of the three matches.
xdotool mousemove 700 600 click 1; sleep 0.5
xdotool key ctrl+f; sleep 1; xdotool type --delay 90 "apple"; sleep 1.5
xdotool mousemove 910 96 click 1; sleep 2
e=$(entries apple); [ "$e" = 3 ] && pass "the list shows an entry for each of the 3 matches" || fail "the list shows $e entries (3 matches)"

# 2. The third entry clicked: the third match selected - Edit > Cut takes out that word, not the others.
xdotool mousemove 120 $(( LIST_TOP + 2 * ENTRY + ENTRY / 2 )) click 1; sleep 1.5
xdotool mousemove 82 48 click 1; sleep 1.2; xdotool mousemove 100 155 click 1; sleep 1.5
WANT=$(sed 's/Some apple three/Some  three/' "$T/fruit.orig")
until_ok '[ "$(text)" = "$WANT" ]' 5 && pass "the third entry clicked selects the third match (Edit > Cut took out 'apple' in 'Some apple three')" || fail "after the click and Cut: $(text | grep -n . | tr '\n' ' ')"
xdotool key ctrl+z; sleep 1.5
until_ok 'original' 5 && pass "Ctrl+Z puts it back" || fail "after Ctrl+Z: $(text | grep -n . | tr '\n' ' ')"

# 3. Another search typed in the bar: the list follows it (one match).
xdotool mousemove 700 96 click 1; sleep 0.5; xdotool key --repeat 5 --delay 60 BackSpace; xdotool type --delay 90 "pear"; sleep 2
e=$(entries pear); [ "$e" = 1 ] && pass "another search: the list shows its one match" || fail "another search: the list shows $e entries (1 match)"
cmp -s "$F" "$T/fruit.orig" && pass "the file on disk untouched throughout" || fail "the file changed on disk"
end
