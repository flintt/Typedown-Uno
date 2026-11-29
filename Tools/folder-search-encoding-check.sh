#!/bin/bash
# Folder search finds Chinese and Japanese in files of a legacy East Asian encoding with no byte order mark (GBK,
# Shift-JIS): their text is read as the editor reads it and in each such encoding that reads it; read as UTF-8 only,
# their ASCII words were found and their Chinese or Japanese never (Typedown's audit of 2026-11-24, F5). The hit opens
# its file, and the GBK one opens showing its Chinese (the editor finds its encoding, Typedown 412395bf); a word in no
# file finds nothing. (A few Japanese characters in Shift-JIS read as Chinese in GBK too: the editor, as Typedown's,
# takes them for GBK in a program running in English - the file's text is only reported for it.)
#
# Runs under Xvfb + xfwm4 in an isolated profile (the folder of the files open in the side pane): Ctrl+Shift+F, the
# words typed in the search box with real keys, the one content hit clicked; the file opened read through typedownctl
# (CTL, or build Typedown.Cli first), the pane from screenshots. Needs Xvfb, xfwm4, xdotool, ImageMagick, python3.
#
#   [CTL=typedownctl] Tools/folder-search-encoding-check.sh [path to Typedown.Uno] [display number]
set -u
HERE=$(cd "$(dirname "$0")/.." && pwd)
UNO=${1:-$HERE/Typedown.Uno/bin/Debug/net9.0-desktop/Typedown.Uno}
D=${2:-72}
CTL=${CTL:-"${DOTNET:-$HOME/.dotnet/dotnet} $HERE/Typedown.Cli/bin/Debug/net9.0/typedownctl.dll"}
T=$(mktemp -d /tmp/typedown-folder-search-encoding.XXXXXX)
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
printf '{ "AllowLocalAutomation": true, "FileStartupAction": 0, "FolderStartupAction": 1, "LastFolder": "%s", "Language": "en", "AutoSave": false }' "$T/docs" > "$T/data/Typedown.Uno/settings.json"
# The names hold none of the words looked for: a hit is the contents'.
python3 -c 'import sys; d=sys.argv[1]
open(d+"/meeting-gbk.md","wb").write("# Notes\n\nkeyword 北京\n".encode("gb18030"))
open(d+"/trip-sjis.md","wb").write("# Trip\n\nkeyword 東京\n".encode("shift_jis"))
open(d+"/plain.md","w",encoding="utf-8").write("# Plain\n\nnothing in Chinese here\n")' "$T/docs"
Xvfb ":$D" -screen 0 1200x800x24 >/dev/null 2>&1 & XV=$!
sleep 1
DISPLAY=":$D" xfwm4 >/dev/null 2>&1 & WM=$!
sleep 1
export DOTNET_ROOT=${DOTNET_ROOT:-/root/.dotnet} HOME=$T/home XDG_DATA_HOME=$T/data XDG_RUNTIME_DIR=$T/run XDG_CONFIG_HOME=$T/home/.config DISPLAY=":$D"
"$UNO" > "$T/app.log" 2>&1 & APP=$!
SOCK=$T/run/typedown/automation.v1.sock
for _ in $(seq 1 60); do [ -S "$SOCK" ] && break; sleep 0.5; done
ctl() { $CTL --json --endpoint "$SOCK" "$@"; }
ok=1; pass() { echo "PASS $1"; }; fail() { echo "FAIL $1"; ok=0; }
end() { echo "OVERALL $([ $ok = 1 ] && echo PASS || echo FAIL)"; [ $ok = 1 ]; exit; }
paths() { ctl documents 2>/dev/null | python3 -c 'import json,sys; [print(d.get("path") or "-") for d in json.load(sys.stdin)["documents"]]'; }
# A document's text by its path, its line breaks as |.
text() { local id; id=$(ctl documents | python3 -c 'import json,sys; print(next((d["documentId"] for d in json.load(sys.stdin)["documents"] if d.get("path") == sys.argv[1]), ""))' "$1")
  [ -n "$id" ] && ctl get "$id" --latest --text | python3 -c 'import json,sys; print(json.load(sys.stdin)["text"].rstrip("\n").replace("\n","|"))' 2>/dev/null; }
until_ok() { local n=$(( ${2:-10} * 4 )); for _ in $(seq 1 $n); do eval "$1" && return 0; sleep 0.25; done; return 1; }
shot() { import -window root "$T/$1.png" 2>/dev/null; }
# The search pane's results (below the box), one screenshot against another.
same_pane() { [ "$(compare -metric AE "$T/$1.png[250x500+0+120]" "$T/$2.png[250x500+0+120]" null: 2>&1 | cut -d' ' -f1 | cut -d. -f1)" -lt 200 ]; }
until_ok '[ "$(paths)" = "-" ]' 30 || { tail -30 "$T/app.log"; fail "no document through typedownctl (CTL built? the app up?)"; end; }
sleep 3
W=$(xdotool search --onlyvisible --name "Typedown" | tail -1); xdotool windowactivate --sync "$W" 2>/dev/null; sleep 0.5
xdotool mousemove 600 300 click 1; sleep 0.5
xdotool key ctrl+shift+f; sleep 1.5
# The search box (the editor's page keeps the keyboard until the box is clicked).
# A hit opened, the document's find bar shows the words and holds the keyboard: Escape closes it, Ctrl+Shift+F comes
# back to the folder search.
search() { xdotool key Escape; sleep 0.5; xdotool key ctrl+shift+f; sleep 1; xdotool mousemove 100 92 click 1; sleep 0.5; xdotool key ctrl+a BackSpace; sleep 0.5; xdotool type --clearmodifiers "$1"; sleep 3; }
# The first content hit: below "Filename matches (0)" and "Content matches (n)".
open_hit() { xdotool mousemove 65 250 click 1; }

# A word in no file: the results the control for "nothing found".
search '上海'; shot none
search '北京'; shot gbk
same_pane none gbk && fail "北京 (GBK file): the pane shows no hit" || pass "北京 (GBK file): the pane shows a hit"
open_hit
until_ok 'paths | grep -qx "$T/docs/meeting-gbk.md"' 8 && pass "the hit opens the GBK file" || fail "clicking the first hit opened: $(paths | tr '\n' ';')"
# The editor reads it as GBK too (TextFileFormat's guess): its Chinese shown, not replacement characters.
until_ok '[ "$(text "$T/docs/meeting-gbk.md")" = "# Notes||keyword 北京" ]' 8 && pass "the GBK file opens showing its Chinese" || fail "the GBK file shows: $(text "$T/docs/meeting-gbk.md")"
search '東京'; shot sjis
same_pane none sjis && fail "東京 (Shift-JIS file): the pane shows no hit" || pass "東京 (Shift-JIS file): the pane shows a hit"
open_hit
until_ok 'paths | grep -qx "$T/docs/trip-sjis.md"' 8 && pass "the hit opens the Shift-JIS file" || fail "clicking the first hit opened: $(paths | tr '\n' ';')"
echo "INFO the Shift-JIS file (two Japanese characters) shows: $(text "$T/docs/trip-sjis.md")"
# Control: the ASCII word of both files was found before too, and still is.
search 'keyword'; shot ascii
same_pane none ascii && fail "keyword: the pane shows no hit" || pass "keyword (in both files): the pane shows hits"
search '上海'; shot none2
same_pane none none2 && pass "a word in no file still finds nothing" || fail "the pane for a word in no file changed"
[ "$(paths | grep -c plain.md)" = 0 ] && pass "the UTF-8 file with none of the words never opened" || fail "plain.md opened"
end
