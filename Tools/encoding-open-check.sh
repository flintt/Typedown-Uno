#!/bin/bash
# A file in a legacy East Asian encoding with no byte order mark (GBK, Shift-JIS) opens showing its text, and an edit
# saved is written back in that encoding: the file's bytes are its text and the edit's, in GBK or Shift-JIS, its line
# endings kept. Every file with no mark was read as UTF-8: the Chinese or Japanese came up as
# replacement characters, and the save wrote those over the text for good (Typedown 412395bf). A file that no encoding
# reads whole is still read as UTF-8 marked lossy, and the automatic save leaves it alone.
#
# Runs under Xvfb + xfwm4 in an isolated profile, in English (so the language is not what finds the encoding), with
# automatic saving on: the two files given on the command line, each tab shown with Ctrl+Tab, the text typed at the
# end of each and Ctrl+S - all real keys; the documents' text read through typedownctl (CTL, or build Typedown.Cli first), the bytes from
# disk. Needs Xvfb, xfwm4, xdotool, python3.
#
#   [CTL=typedownctl] Tools/encoding-open-check.sh [path to Typedown.Uno] [display number]
set -u
HERE=$(cd "$(dirname "$0")/.." && pwd)
UNO=${1:-$HERE/Typedown.Uno/bin/Debug/net9.0-desktop/Typedown.Uno}
D=${2:-73}
CTL=${CTL:-"${DOTNET:-$HOME/.dotnet/dotnet} $HERE/Typedown.Cli/bin/Debug/net9.0/typedownctl.dll"}
T=$(mktemp -d /tmp/typedown-encoding-open.XXXXXX)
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
# Automatic saving on: the lossy file must not be written by it.
printf '{ "AllowLocalAutomation": true, "FileStartupAction": 0, "FolderStartupAction": 0, "Language": "en", "AutoSave": true, "OpenFilesInNewTab": true }' > "$T/data/Typedown.Uno/settings.json"
G=$T/docs/meeting-gbk.md
S=$T/docs/trip-sjis.md
B=$T/docs/broken.md
# A paragraph each, as a reader's notes would be; the Shift-JIS one with CRLF line endings. The broken one: bytes no
# encoding reads whole.
python3 -c 'import sys; d=sys.argv[1]
open(d+"/meeting-gbk.md","wb").write("# 会议记录\n\n今天的会议讨论了产品发布计划和市场推广方案，下周继续跟进。天气、学习、工作、朋友、电脑、软件。".encode("gb18030"))
open(d+"/trip-sjis.md","wb").write("# 旅行の記録\r\n\r\nこれは文字コードの判定をテストするための日本語の文章です。ひらがな、カタカナ、漢字が混ざっています。東京、大阪、京都。".encode("shift_jis"))
open(d+"/broken.md","wb").write(bytes([0x23,0x20,0x41,0x0A,0x0A,0xFF,0xFE,0x80,0x81,0xC0,0x20,0xF5,0x90]))' "$T/docs"
cp "$B" "$T/broken.orig"
Xvfb ":$D" -screen 0 1200x800x24 >/dev/null 2>&1 & XV=$!
sleep 1
DISPLAY=":$D" xfwm4 >/dev/null 2>&1 & WM=$!
sleep 1
export DOTNET_ROOT=${DOTNET_ROOT:-/root/.dotnet} HOME=$T/home XDG_DATA_HOME=$T/data XDG_RUNTIME_DIR=$T/run XDG_CONFIG_HOME=$T/home/.config DISPLAY=":$D" LANG=en_US.UTF-8 LC_ALL=en_US.UTF-8
"$UNO" "$G" "$S" > "$T/app.log" 2>&1 & APP=$!
SOCK=$T/run/typedown/automation.v1.sock
for _ in $(seq 1 60); do [ -S "$SOCK" ] && break; sleep 0.5; done
ctl() { $CTL --json --endpoint "$SOCK" "$@"; }
ok=1; pass() { echo "PASS $1"; }; fail() { echo "FAIL $1"; ok=0; }
end() { echo "OVERALL $([ $ok = 1 ] && echo PASS || echo FAIL)"; [ $ok = 1 ]; exit; }
docs() { ctl documents 2>/dev/null | python3 -c 'import json,sys; [print((d.get("path") or "-") + " " + str(d["active"]).lower() + " " + str(d["saved"]).lower()) for d in json.load(sys.stdin)["documents"]]'; }
id_of() { ctl documents | python3 -c 'import json,sys; print(next(d["documentId"] for d in json.load(sys.stdin)["documents"] if d.get("path") == sys.argv[1]))' "$1"; }
# A document's text, its line breaks as |.
text() { ctl get "$(id_of "$1")" --latest --text | python3 -c 'import json,sys; print(json.load(sys.stdin)["text"].rstrip("\n").replace("\n","|"))'; }
# The file's bytes decoded strictly in an encoding (an error if they are not that encoding), line breaks as |.
disk_as() { python3 -c 'import sys; print(open(sys.argv[1],"rb").read().decode(sys.argv[2]).rstrip("\r\n").replace("\r\n","|").replace("\n","|"))' "$1" "$2" 2>/dev/null || echo "(not $2)"; }
is_utf8() { python3 -c 'import sys; open(sys.argv[1],"rb").read().decode("utf-8")' "$1" 2>/dev/null; }
until_ok() { local n=$(( ${2:-10} * 4 )); for _ in $(seq 1 $n); do eval "$1" && return 0; sleep 0.25; done; return 1; }
until_ok '[ "$(docs | wc -l)" = 2 ]' 30 || { tail -30 "$T/app.log"; fail "no two documents through typedownctl (CTL built? the app up?): $(docs | tr '\n' ';')"; end; }
sleep 3
W=$(xdotool search --onlyvisible --name "Typedown" | tail -1); xdotool windowactivate --sync "$W" 2>/dev/null; sleep 0.5
GT='# 会议记录||今天的会议讨论了产品发布计划和市场推广方案，下周继续跟进。天气、学习、工作、朋友、电脑、软件。'
ST='# 旅行の記録||これは文字コードの判定をテストするための日本語の文章です。ひらがな、カタカナ、漢字が混ざっています。東京、大阪、京都。'
until_ok '[ "$(text "$G")" = "$GT" ]' 10 && pass "the GBK file shows its Chinese" || fail "the GBK file shows: $(text "$G" | cut -c1-80)"
until_ok '[ "$(text "$S")" = "$ST" ]' 10 && pass "the Shift-JIS file shows its Japanese" || fail "the Shift-JIS file shows: $(text "$S" | cut -c1-80)"

# Each one edited at its end and saved with Ctrl+S, in the tab shown.
edit_save() { # path, encoding
  local f=$1
  until_ok '[ "$(docs | grep -c "^$f true ")" = 1 ]' 3 || { xdotool key ctrl+Tab; until_ok '[ "$(docs | grep -c "^$f true ")" = 1 ]' 5; }
  sleep 1.5; xdotool mousemove 600 400 click 1; sleep 0.5; xdotool key ctrl+End; sleep 0.3
  xdotool type --clearmodifiers ' OK'
  sleep 0.5; xdotool key ctrl+s
}
edit_save "$G"
until_ok '[ "$(disk_as "$G" gb18030)" = "$GT OK" ]' 10 && pass "saved: the GBK file holds its text and the edit, in GBK" || fail "the GBK file on disk: $(disk_as "$G" gb18030 | cut -c1-90)"
is_utf8 "$G" && fail "the GBK file was written as UTF-8" || pass "the GBK file is not UTF-8 (still GBK)"
edit_save "$S"
until_ok '[ "$(disk_as "$S" shift_jis)" = "$ST OK" ]' 10 && pass "saved: the Shift-JIS file holds its text and the edit, in Shift-JIS" || fail "the Shift-JIS file on disk: $(disk_as "$S" shift_jis | cut -c1-90)"
is_utf8 "$S" && fail "the Shift-JIS file was written as UTF-8" || pass "the Shift-JIS file is not UTF-8 (still Shift-JIS)"
python3 -c 'import sys; b=open(sys.argv[1],"rb").read(); sys.exit(0 if b.count(b"\r\n")>=2 and b.count(b"\r\n")==b.count(b"\n") else 1)' "$S" && pass "its CRLF line endings kept" || fail "the Shift-JIS file's line endings changed"
until_ok '[ "$(docs | grep -c " true true$")" = 1 ] && [ "$(docs | grep -c " false$")" = 0 ]' 5 && pass "both documents saved" || fail "the documents: $(docs | tr '\n' ';')"

# Control: a file no encoding reads whole, edited with automatic saving on, is not written over.
timeout 30 "$UNO" "$B" > "$T/second-launch.log" 2>&1 &
until_ok '[ "$(docs | grep -c "^$B true ")" = 1 ]' 20 || { fail "broken.md did not open: $(docs | tr '\n' ';')"; end; }
sleep 2; xdotool mousemove 600 400 click 1; sleep 0.5; xdotool key ctrl+End; xdotool type --clearmodifiers ' typed'
sleep 6
cmp -s "$B" "$T/broken.orig" && pass "a file no encoding reads whole is not written by the automatic save" || fail "broken.md was written: $(od -An -tx1 "$B" | head -2 | tr -s ' ')"
grep -q 'decoded lossily' "$T/app.log" && pass "the log says the automatic save was skipped as lossy" || fail "no lossy skip in the log"
end
