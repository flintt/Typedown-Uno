#!/bin/bash
# A tab's right-click menu: Copy path puts the tab's file's path on the clipboard, Show in file manager opens its folder,
# Close tabs to the right closes the tabs after it, Close others closes every other tab and shows it; an untitled tab's
# file items are off (its Copy path copies nothing). Before, the menu had only Add to favorites (Typedown 7208fc068).
#
# Runs under Xvfb + xfwm4 in an isolated profile, in English: four files open in tabs (typedownctl open), real right-clicks on the tabs
# where they are drawn (a 1200x800 screen; the strip shares its width among the tabs, 240 px each at most) and clicks on
# the menu's rows; the clipboard read with xclip, the folder opened caught by an xdg-open of the run's own on the app's
# PATH, the tabs open and the one shown through typedownctl (CTL, or build Typedown.Cli first), the files from disk.
# Needs Xvfb, xfwm4, xdotool, xclip, python3.
#
#   [CTL=typedownctl] Tools/tab-menu-check.sh [path to Typedown.Uno] [display number]
set -u
HERE=$(cd "$(dirname "$0")/.." && pwd)
UNO=${1:-$HERE/Typedown.Uno/bin/Debug/net9.0-desktop/Typedown.Uno}
D=${2:-87}
CTL=${CTL:-"${DOTNET:-$HOME/.dotnet/dotnet} $HERE/Typedown.Cli/bin/Debug/net9.0/typedownctl.dll"}
T=$(mktemp -d /tmp/typedown-tab-menu.XXXXXX)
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
mkdir -p "$T/home" "$T/data/Typedown.Uno" "$T/run" "$T/docs" "$T/bin" && chmod 700 "$T/run"
for n in one two three four; do printf '# %s\n\nText of %s.\n' "$n" "$n" > "$T/docs/$n.md"; done
( cd "$T/docs" && md5sum *.md > "$T/sums.before" )
printf '{ "AllowLocalAutomation": true, "FileStartupAction": 0, "FolderStartupAction": 0, "Language": "en", "AutoSave": false }' > "$T/data/Typedown.Uno/settings.json"
# What the app opens with the system's opener: written down, nothing opened.
printf '#!/bin/sh\nprintf "%%s\\n" "$1" >> "%s"\n' "$T/opened.txt" > "$T/bin/xdg-open"; chmod +x "$T/bin/xdg-open"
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
PATH="$T/bin:$PATH" "$UNO" "$T/docs/one.md" > "$LOG" 2>&1 & APP=$!
for _ in $(seq 1 60); do [ -S "$SOCK" ] && break; sleep 0.5; done
# The documents open, by name in tab order, the one shown marked with a *.
tabs() { ctl documents 2>/dev/null | python3 -c 'import json,os,sys; print(" ".join((os.path.basename(d["path"]) if d["path"] else "untitled") + ("*" if d["active"] else "") for d in json.load(sys.stdin)["documents"]))'; }
until_ok '[ "$(tabs)" = "one.md*" ]' 30 || { tail -30 "$LOG"; fail "one.md not open through typedownctl (CTL built? the app up?): $(tabs)"; end; }
# The other three opened one after another, each in a tab of its own.
for n in two three four; do ctl open "$T/docs/$n.md" >/dev/null; sleep 1; done
until_ok '[ "$(tabs | tr -d "*")" = "one.md two.md three.md four.md" ]' 15 || { fail "four tabs not open: $(tabs)"; end; }
sleep 4
W=$(xdotool search --onlyvisible --name "Typedown" | tail -1); xdotool windowactivate --sync "$W" 2>/dev/null; sleep 0.5
clip() { xclip -selection clipboard -o 2>/dev/null; }
# The middle of tab $1 (from 1) of $2 tabs: the strip (the side pane closed) from x 8 to 995 at y 93, shared, 240 px a tab
# at most.
tab_x() { python3 -c "w = min(240, 987 / $2); print(int(8 + w * ($1 - 0.5)))"; }
# A right-click on tab $1 of $2, then the menu's row $3: Close 0, Close others 1, Close tabs to the right 2, then (after a
# line) Add to favorites 3, Show in file manager 4, Copy path 5, Show in side pane 6 - for an untitled tab "Not saved to
# a file yet" first, the others one row down.
menu_item() {
  local x; x=$(tab_x "$1" "$2")
  xdotool mousemove "$x" 93 click 3; sleep 1.5
  local y=$((93 + 18 + 33 * $3)); [ "$3" -ge 3 ] && y=$((y + 3))
  xdotool mousemove "$((x + 50))" "$y"; sleep 0.4; xdotool click 1; sleep 2
}

# 1. Copy path on the second tab: two.md's path on the clipboard.
printf 'nothing' | xclip -selection clipboard -i 2>/dev/null
menu_item 2 4 5
until_ok '[ "$(clip)" = "$T/docs/two.md" ]' 5 && pass "Copy path: the clipboard has two.md's path" || fail "Copy path: the clipboard has '$(clip | head -c 100)'"

# 2. Show in file manager on the third tab: its folder opened.
menu_item 3 4 4
until_ok '[ -s "$T/opened.txt" ]' 5
[ "$(cat "$T/opened.txt" 2>/dev/null)" = "$T/docs" ] && pass "Show in file manager opens the file's folder" || fail "Show in file manager opened '$(cat "$T/opened.txt" 2>/dev/null)' (wanted $T/docs)"

# 3. Close tabs to the right on the second tab: three and four gone.
menu_item 2 4 2
until_ok '[ "$(tabs | tr -d "*")" = "one.md two.md" ]' 8 && pass "Close tabs to the right: one.md and two.md left ($(tabs))" || fail "Close tabs to the right: the tabs are $(tabs)"

# 4. Close others on the second tab: two.md alone, shown.
menu_item 2 2 1
until_ok '[ "$(tabs)" = "two.md*" ]' 8 && pass "Close others: two.md alone and shown" || fail "Close others: the tabs are $(tabs)"
grep -q "tab menu: close others - 1 of 1 closed" "$LOG" && grep -q "tab menu: close tabs to the right - 2 closed" "$LOG" && pass "the log says how many each closed" || fail "the log has no tab menu lines"

# 5. An untitled tab: its file items off - Copy path copies nothing.
xdotool key ctrl+n; sleep 2
until_ok '[ "$(tabs)" = "two.md untitled*" ]' 5 || fail "Ctrl+N: the tabs are $(tabs)"
printf 'sentinel' | xclip -selection clipboard -i 2>/dev/null
menu_item 2 2 6
xdotool key Escape; sleep 0.5
[ "$(clip)" = "sentinel" ] && pass "an untitled tab's Copy path is off: nothing copied" || fail "an untitled tab's Copy path put '$(clip | head -c 100)' on the clipboard"
( cd "$T/docs" && md5sum *.md > "$T/sums.after" )
cmp -s "$T/sums.before" "$T/sums.after" && pass "no file written" || fail "files changed on disk"
end
