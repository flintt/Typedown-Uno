#!/bin/bash
# The status bar's save state and zoom: "Saved · <time>" for a file as it opens (its time on disk), "Not saved · <time>"
# once it is edited, "Saved · <the new time>" after Ctrl+S; the zoom's percent 100%, 113% after Ctrl+= (the font size
# 18), back after Ctrl+- and Ctrl+0. Before, the bar had neither and there was no zoom (Typedown efce40aa4, 6a7356057).
#
# Runs under Xvfb + xfwm4 in an isolated profile, in English: the edit, Ctrl+S and the zoom keys typed with real keys
# (xdotool); what the bar says from the app's log (each change: "status bar: save state '...'", "status bar: zoom N%"),
# the time against the file's own on disk, the bar's right end measured on the screen before and after (ImageMagick),
# the font size through typedownctl's settings (CTL, or build Typedown.Cli first), the file from disk. Needs Xvfb,
# xfwm4, xdotool, ImageMagick, python3.
#
#   [CTL=typedownctl] Tools/status-bar-check.sh [path to Typedown.Uno] [display number]
set -u
HERE=$(cd "$(dirname "$0")/.." && pwd)
UNO=${1:-$HERE/Typedown.Uno/bin/Debug/net9.0-desktop/Typedown.Uno}
D=${2:-88}
CTL=${CTL:-"${DOTNET:-$HOME/.dotnet/dotnet} $HERE/Typedown.Cli/bin/Debug/net9.0/typedownctl.dll"}
T=$(mktemp -d /tmp/typedown-status-bar.XXXXXX)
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
printf '# Note\n\nSome text.\n' > "$F"
# Written yesterday: the bar shows the weekday and the time; saved now, the time alone.
touch -d "yesterday 09:30" "$F"
printf '{ "AllowLocalAutomation": true, "FileStartupAction": 0, "FolderStartupAction": 0, "Language": "en", "AutoSave": false, "FontSize": 16 }' > "$T/data/Typedown.Uno/settings.json"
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
fontsize() { ctl settings get editor.fontSize | python3 -c 'import json,sys; print(json.load(sys.stdin)["values"]["editor.fontSize"])'; }
# The file's time on disk as the bar writes it in English: "9:30 AM" today, "Fri 9:30 AM" within the week.
when() { python3 - "$F" "$1" <<'EOF'
import datetime, os, sys
t = datetime.datetime.fromtimestamp(os.path.getmtime(sys.argv[1]))
clock = t.strftime('%I:%M %p').lstrip('0')
print(clock if sys.argv[2] == 'today' else t.strftime('%a ') + clock)
EOF
}
# The last save state the log has: the text after "status bar: save state", the narrow no-break space of ICU plain.
state() { grep "status bar: save state" "$LOG" | tail -1 | sed "s/.*save state '\(.*\)'/\1/" | sed 's/\xe2\x80\xaf/ /g; s/\xc2\xa0/ /g'; }
# The status bar's right end (the encoding, the save state, the zoom, the count) as it is drawn now.
bar() { import -window root -crop 500x22+530+647 +repage "$T/bar-$1.png" 2>/dev/null; }
differs() { [ "$(compare -metric AE "$T/bar-$1.png" "$T/bar-$2.png" null: 2>&1 | cut -d' ' -f1)" -gt 30 ] 2>/dev/null; }
sleep 4
W=$(xdotool search --onlyvisible --name "Typedown" | tail -1); xdotool windowactivate --sync "$W" 2>/dev/null; sleep 0.5

# 1. As it opens: saved, yesterday's weekday and time.
WANT="Saved · $(when week)"
until_ok '[ "$(state)" = "$WANT" ]' 5 && pass "as it opens the bar says '$(state)'" || fail "as it opens the bar says '$(state)' (wanted '$WANT')"
bar open

# 2. Edited: not saved, the time on disk still after it.
xdotool mousemove 600 300 click 1; sleep 0.3; xdotool key ctrl+End; xdotool type --delay 60 ' More'; sleep 1.5
WANT="Not saved · $(when week)"
until_ok '[ "$(state)" = "$WANT" ]' 5 && pass "edited, the bar says '$(state)'" || fail "edited, the bar says '$(state)' (wanted '$WANT')"
bar edited

# 3. Ctrl+S: saved, the time it was written (today: the time alone), and the bar drawn anew.
xdotool key ctrl+s
until_ok 'grep -q "More" "$F"' 5 || fail "Ctrl+S did not write the file"
WANT="Saved · $(when today)"
until_ok '[ "$(state)" = "$WANT" ]' 5 && pass "after Ctrl+S the bar says '$(state)', the file's new time" || fail "after Ctrl+S the bar says '$(state)' (wanted '$WANT')"
sleep 0.5; bar saved
differs edited saved && pass "the bar drawn anew after the save" || fail "the bar looks the same after the save"

# 4. The zoom: 100% to start; Ctrl+= 113% (font size 18), the bar drawn anew; Ctrl+- 15 (94%); Ctrl+0 16 (100%).
grep -q "status bar: zoom 100%" "$LOG" && pass "the zoom shows 100% to start" || fail "no 'zoom 100%' in the log"
xdotool key ctrl+equal; sleep 1
until_ok '[ "$(fontsize)" = 18 ]' 5 && until_ok 'grep "status bar: zoom" "$LOG" | tail -1 | grep -q "zoom 113%"' 3 && pass "Ctrl+= zooms in: font size 18, the bar says 113%" || fail "after Ctrl+= the font size is $(fontsize), the bar's last zoom: $(grep 'status bar: zoom' "$LOG" | tail -1)"
sleep 0.5; bar zoomed
differs saved zoomed && pass "the bar drawn anew with the zoom" || fail "the bar looks the same after Ctrl+="
xdotool key ctrl+minus ctrl+minus; sleep 1
until_ok '[ "$(fontsize)" = 15 ]' 5 && until_ok 'grep "status bar: zoom" "$LOG" | tail -1 | grep -q "zoom 94%"' 3 && pass "Ctrl+- twice zooms out: font size 15, 94%" || fail "after Ctrl+- twice the font size is $(fontsize)"
xdotool key ctrl+0; sleep 1
until_ok '[ "$(fontsize)" = 16 ]' 5 && until_ok 'grep "status bar: zoom" "$LOG" | tail -1 | grep -q "zoom 100%"' 3 && pass "Ctrl+0 back to 100%" || fail "after Ctrl+0 the font size is $(fontsize)"
[ "$(ctl get "$ID" --latest --text | python3 -c 'import json,sys; sys.stdout.write(json.load(sys.stdin)["text"])')" = "$(printf '# Note\n\nSome text. More')" ] && pass "the zoom keys typed nothing into the document" || fail "the document's text changed with the zoom keys"
end
