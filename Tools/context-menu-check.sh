#!/bin/bash
# The editor's context menu by the object right-clicked (Typedown's ContextMenuTarget items): a link's Open link, Copy link
# address, Edit link and Remove link; a picture's Open image location; a table's Copy table and its Table submenu - each
# menu taller than the one on plain text by its own rows, and the items doing what they say: Copy link address puts the
# address on the clipboard, Remove link keeps the link's text and Ctrl+Z puts it back, Open image location opens the
# picture's folder, Copy table copies the table's Markdown, Table > Insert row below adds a row under the cell's and
# Ctrl+Z takes it away. Before, the menu had only Copy content for a table (Typedown 221130d06).
#
# Runs under Xvfb + xfwm4 in an isolated profile, in English, the side pane's outline open: real right-clicks and clicks
# at the places the document is drawn (a 1200x800 screen); each menu's height measured on the screen (the difference
# from before it opened, ImageMagick); the clipboard read with xclip; the folder opened caught by an xdg-open of the run's
# own on the app's PATH; the document through typedownctl (CTL, or build Typedown.Cli first) and the file from disk.
# Needs Xvfb, xfwm4, xdotool, ImageMagick, xclip, python3.
#
#   [CTL=typedownctl] Tools/context-menu-check.sh [path to Typedown.Uno] [display number]
set -u
HERE=$(cd "$(dirname "$0")/.." && pwd)
UNO=${1:-$HERE/Typedown.Uno/bin/Debug/net9.0-desktop/Typedown.Uno}
D=${2:-77}
CTL=${CTL:-"${DOTNET:-$HOME/.dotnet/dotnet} $HERE/Typedown.Cli/bin/Debug/net9.0/typedownctl.dll"}
T=$(mktemp -d /tmp/typedown-context-menu.XXXXXX)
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
mkdir -p "$T/home" "$T/data/Typedown.Uno" "$T/run" "$T/docs/pics" "$T/bin" && chmod 700 "$T/run"
SET=$T/data/Typedown.Uno/settings.json
printf '{ "AllowLocalAutomation": true, "FileStartupAction": 0, "FolderStartupAction": 0, "Language": "en", "AutoSave": false, "SidePaneOpen": true, "SidePanePage": 1 }' > "$SET"
F=$T/docs/sections.md
printf '# Alpha\n\nIntro with [Typedown](https://example.com/td) link.\n\n![pic](pics/dot.png)\n\n| A | B |\n| --- | --- |\n| 1 | 2 |\n\n## Alpha one\n\nText a1.\n\n# Beta\n\nText b.\n\n## Beta one\n\nText b1.\n\n# Gamma\n\nText g.\n' > "$F"
cp "$F" "$T/sections.orig"
convert -size 40x30 xc:red "$T/docs/pics/dot.png"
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
ID= LOG=$T/app.log
rm -f "$SOCK"
PATH="$T/bin:$PATH" "$UNO" "$F" > "$LOG" 2>&1 & APP=$!
for _ in $(seq 1 60); do [ -S "$SOCK" ] && break; sleep 0.5; done
for _ in $(seq 1 40); do
  ID=$(ctl documents 2>/dev/null | python3 -c 'import json,sys; print(json.load(sys.stdin)["documents"][0]["documentId"])' 2>/dev/null) && [ -n "$ID" ] && break
  sleep 0.5
done
[ -n "$ID" ] || { tail -30 "$LOG"; fail "no document through typedownctl (CTL built? the app up?)"; end; }
text() { ctl get "$ID" --latest --text | python3 -c 'import json,sys; sys.stdout.write(json.load(sys.stdin)["text"])'; }
until_ok '[ "$(text 2>/dev/null)" = "$(cat "$T/sections.orig")" ]' 20 || fail "the document did not show its text: $(text | head -3)"
sleep 3
W=$(xdotool search --onlyvisible --name "Typedown" | tail -1); xdotool windowactivate --sync "$W" 2>/dev/null; sleep 0.5
clip() { xclip -selection clipboard -o 2>/dev/null; }
# A right-click at $1,$2; the height of what came up below and right of it (the menu), measured against the screen before.
# The screenshots kept under the name $3.
menu_at() {
  local n=$3; import -window root "$T/before$n.png" 2>/dev/null
  xdotool mousemove "$1" "$2" click 3; sleep 1.5
  import -window root "$T/menu$n.png" 2>/dev/null
  convert "$T/before$n.png" "$T/menu$n.png" -compose difference -composite -crop "150x500+$(($1 + 3))+$(($2 + 12))" +repage \
    -colorspace gray -threshold 4% -trim -format '%@' info: 2>/dev/null | python3 -c 'import re,sys; m=re.match(r"(\d+)x(\d+)\+(\d+)\+(\d+)", sys.stdin.read()); print(int(m.group(2))+int(m.group(4)) if m else 0)'
}
# The item on row $3 (from 0) of the menu opened at $1,$2: 27 px a row from 18 px below the click.
item() { xdotool mousemove "$(($1 + 30))" "$(($2 + 18 + 27 * $3))"; sleep 0.4; xdotool click 1; sleep 1.5; }
close_menu() { xdotool key Escape; sleep 0.5; }
ROW=27

# 1. Plain text: the menu without object items - its height the measure for the others.
H0=$(menu_at 330 175 text); close_menu
[ "$H0" -gt 200 ] && pass "on plain text the menu comes up ($H0 px)" || fail "on plain text: menu $H0 px"

# 2. A link: four rows of its own and a line; Copy link address, Remove link (the text kept), Ctrl+Z.
h=$(menu_at 430 175 link)
d=$((h - H0)); [ $d -ge $((4 * ROW)) ] && [ $d -le $((4 * ROW + 20)) ] && pass "on a link the menu has its four items ($d px more than on text)" || fail "on a link the menu is $h px ($d more than on text; four rows: $((4 * ROW))-$((4 * ROW + 20)))"
printf 'nothing' | xclip -selection clipboard -i 2>/dev/null
item 430 175 1
until_ok '[ "$(clip)" = "https://example.com/td" ]' 5 && pass "Copy link address: the clipboard has the address" || fail "Copy link address: the clipboard has '$(clip | head -c 80)'"
[ "$(text)" = "$(cat "$T/sections.orig")" ] && pass "copying the address changed nothing in the document" || fail "copying the address changed the text"
menu_at 430 175 link2 >/dev/null
item 430 175 3
WANT=$(sed 's/\[Typedown\](https:\/\/example.com\/td)/Typedown/' "$T/sections.orig")
until_ok '[ "$(text)" = "$WANT" ]' 5 && pass "Remove link: the link gone, its text kept ($(text | sed -n 3p))" || fail "Remove link: line 3 is '$(text | sed -n 3p)'"
xdotool key ctrl+z; sleep 1.5
until_ok '[ "$(text)" = "$(cat "$T/sections.orig")" ]' 5 && pass "Ctrl+Z puts the link back" || fail "after Ctrl+Z line 3 is '$(text | sed -n 3p)'"

# 3. A picture: one row of its own; Open image location opens its folder.
xdotool mousemove 600 126 click 1; sleep 0.5  # the caret to the heading, above where the menu is measured
h=$(menu_at 335 211 picture)
d=$((h - H0)); [ $d -ge $ROW ] && [ $d -le $((ROW + 20)) ] && pass "on a picture the menu has its item ($d px more than on text)" || fail "on a picture the menu is $h px ($d more than on text; one row: $ROW-$((ROW + 20)))"
item 335 211 0
until_ok '[ -s "$T/opened.txt" ]' 5
[ "$(cat "$T/opened.txt" 2>/dev/null)" = "$T/docs/pics" ] && pass "Open image location opens the picture's folder" || fail "Open image location opened '$(cat "$T/opened.txt" 2>/dev/null)' (wanted $T/docs/pics)"
[ "$(text)" = "$(cat "$T/sections.orig")" ] && pass "opening the folder changed nothing in the document" || fail "opening the folder changed the text"

# 4. A table: two rows of its own; Copy table copies its Markdown; Table > Insert row below adds a row; Ctrl+Z.
xdotool mousemove 600 126 click 1; sleep 0.5  # the caret to the heading, above where the menu is measured
h=$(menu_at 333 310 table)
d=$((h - H0)); [ $d -ge $((2 * ROW)) ] && [ $d -le $((2 * ROW + 20)) ] && pass "on a table the menu has its two items ($d px more than on text)" || fail "on a table the menu is $h px ($d more than on text; two rows: $((2 * ROW))-$((2 * ROW + 20)))"
printf 'nothing' | xclip -selection clipboard -i 2>/dev/null
item 333 310 0
until_ok 'clip | grep -q "| A | B |" && clip | grep -q "| 1 | 2 |"' 5 && pass "Copy table: the clipboard has the table's Markdown" || fail "Copy table: the clipboard has '$(clip | head -c 80)'"
menu_at 333 310 table2 >/dev/null
# Table: its submenu beside it; the pointer along its row into the submenu, then down to its second item.
xdotool mousemove 360 355; sleep 0.6; xdotool mousemove 450 355; sleep 0.3; xdotool mousemove 560 355; sleep 0.6
xdotool mousemove 560 382; sleep 0.4; xdotool click 1; sleep 1.5
rows() { text | python3 -c 'import sys; print("/".join(l.replace(" ", "") for l in sys.stdin.read().split("\n") if l.startswith("|")))'; }
until_ok '[ "$(rows)" = "|A|B|/|---|---|/|1|2|/|||" ]' 5 && pass "Table > Insert row below: an empty row under the cell's ($(rows))" || fail "Table > Insert row below: the table's lines are $(rows)"
xdotool key ctrl+z; sleep 1.5
until_ok '[ "$(text)" = "$(cat "$T/sections.orig")" ]' 5 && pass "Ctrl+Z takes the row away" || fail "after Ctrl+Z the table's lines are $(rows)"
cmp -s "$F" "$T/sections.orig" && pass "the file on disk untouched throughout (nothing saved)" || fail "the file changed on disk"
end
