#!/bin/bash
# A file of the last session that is gone (moved, renamed or deleted elsewhere) with unsaved text - its crash backup -
# comes back at the next start as an untitled tab of that text, unsaved, in its place; it was dropped with the file,
# and the backup stayed on disk with no restore offering it (Typedown's A06). A file gone with no backup is dropped as
# before, a file still there is opened. The text recovered is typed on and saved with Ctrl+S, through the Save As
# dialog, to a new file.
#
# Runs under Xvfb + xfwm4 in an isolated profile (restore the session at start, automatic saving off): the session and
# the backup are written as the app writes them, then the app started with no file; the tabs are read through
# typedownctl (CTL, or build Typedown.Cli first), the backups and the file saved from disk. Needs Xvfb, xfwm4,
# xdotool, python3.
#
#   [CTL=typedownctl] Tools/session-backup-check.sh [path to Typedown.Uno] [display number]
set -u
HERE=$(cd "$(dirname "$0")/.." && pwd)
UNO=${1:-$HERE/Typedown.Uno/bin/Debug/net9.0-desktop/Typedown.Uno}
D=${2:-70}
CTL=${CTL:-"${DOTNET:-$HOME/.dotnet/dotnet} $HERE/Typedown.Cli/bin/Debug/net9.0/typedownctl.dll"}
T=$(mktemp -d /tmp/typedown-session-backup.XXXXXX)
cleanup() {
  # The X server goes only after the app has exited (see focus-after-dialog-check.sh).
  if [ -n "${APP:-}" ]; then kill "$APP" 2>/dev/null; for _ in $(seq 1 30); do kill -0 "$APP" 2>/dev/null || break; sleep 0.5; done; kill -9 "$APP" 2>/dev/null; fi
  [ -n "${WM:-}" ] && kill "$WM" 2>/dev/null
  [ -n "${XV:-}" ] && kill "$XV" 2>/dev/null
  wait 2>/dev/null
  if [ "${ok:-0}" = 1 ]; then rm -rf "$T"; else echo "failure artifacts=$T"; fi
}
trap cleanup EXIT
DATA=$T/data/Typedown.Uno
mkdir -p "$T/home" "$DATA/Backup" "$T/run" "$T/docs" && chmod 700 "$T/run"
printf '{ "AllowLocalAutomation": true, "FileStartupAction": 2, "FolderStartupAction": 0, "Language": "en", "AutoSave": false }' > "$DATA/settings.json"
GONE=$T/docs/gone-edited.md      # gone, with unsaved text in its backup
DROPPED=$T/docs/gone-saved.md    # gone, nothing unsaved
THERE=$T/docs/there.md
printf '# There\n\nOn disk' > "$THERE"
GID=aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa1 DID=aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa2 TID=aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa3
# The session and the backup as the app writes them (SessionMemory, AutoBackup: a named file's backup is named by
# the FNV-1a hash of its full path, over its UTF-16 code units, and its file name).
python3 - "$DATA" "$GONE" "$DROPPED" "$THERE" "$GID" "$DID" "$TID" <<'EOF'
import json, os, sys
data, gone, dropped, there, gid, did, tid = sys.argv[1:8]
def fnv(text):
    h = 14695981039346656037
    for c in text.encode('utf-16-le'):
        h ^= c; h = (h * 1099511628211) & 0xFFFFFFFFFFFFFFFF
    return format(h, 'x')
docs = [{"FilePath": gone, "DocumentId": gid}, {"FilePath": dropped, "DocumentId": did}, {"FilePath": there, "DocumentId": tid}]
json.dump({"Documents": docs, "Files": [], "ActiveIndex": 0, "Folder": None, "Time": "2026-11-28T00:00:00Z"}, open(os.path.join(data, "session.json"), "w"))
open(os.path.join(data, "Backup", fnv(gone) + "_" + os.path.basename(gone)), "w").write("# Draft\n\nunsaved words")
EOF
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
# The tabs: path (or -) and saved, one per line.
tabs() { ctl documents 2>/dev/null | python3 -c 'import json,sys; [print((d.get("path") or "-") + " " + str(d["saved"]).lower()) for d in json.load(sys.stdin)["documents"]]'; }
first_id() { ctl documents | python3 -c 'import json,sys; print(json.load(sys.stdin)["documents"][0]["documentId"])'; }
text() { ctl get "$(first_id)" --latest --text | python3 -c 'import json,sys; print(json.load(sys.stdin)["text"].replace("\n","|"))'; }
until_ok() { local n=$(( ${2:-10} * 4 )); for _ in $(seq 1 $n); do eval "$1" && return 0; sleep 0.25; done; return 1; }
until_ok '[ -n "$(tabs)" ]' 30 || { tail -30 "$T/app.log"; fail "no document through typedownctl (CTL built? the app up?)"; end; }
until_ok '[ "$(text 2>/dev/null)" = "# Draft||unsaved words" ]' 20
sleep 1
T1=$(tabs)
EXPECT=$(printf -- '- false\n%s true' "$THERE")
[ "$T1" = "$EXPECT" ] && pass "the session restored as an untitled tab with the gone file's text, then the file still there; the file gone with nothing unsaved dropped" \
  || fail "the tabs restored: $(echo "$T1" | tr '\n' ';') (expected: $(echo "$EXPECT" | tr '\n' ';'))"
[ "$(text)" = "# Draft||unsaved words" ] && pass "the untitled tab shows the unsaved text" || fail "the first tab holds: $(text)"
ls "$DATA/Backup" | grep -q "_gone-edited.md$" && fail "the gone file's backup is still under its name" || pass "the gone file's backup is no longer under its name"
B=$(ls "$DATA/Backup" | grep "untitled-$GID.md$")
[ -n "$B" ] && [ "$(cat "$DATA/Backup/$B")" = "$(printf '# Draft\n\nunsaved words')" ] && pass "it is the untitled document's backup now" || fail "no untitled backup with the text: $(ls "$DATA/Backup" | tr '\n' ' ')"
grep -q "gone-edited.md is gone; its unsaved text kept as an untitled document" "$T/app.log" && pass "the log says so" || fail "nothing in the log"

# Real keys: typed on, saved with Ctrl+S - the Save As dialog, a full path typed, Enter.
W=$(xdotool search --onlyvisible --name "Typedown" | tail -1); xdotool windowactivate --sync "$W" 2>/dev/null; sleep 0.5
xdotool mousemove 350 300 click 1; sleep 0.5; xdotool key ctrl+End
xdotool type --clearmodifiers ' kept'
until_ok '[ "$(text)" = "# Draft||unsaved words kept" ]' 10 && pass "typed on in the recovered tab" || fail "the recovered tab holds $(text) after typing"
xdotool key ctrl+s; sleep 2
xdotool key ctrl+a; xdotool type --clearmodifiers "$T/docs/recovered.md"; xdotool key Return
until_ok '[ -f "$T/docs/recovered.md" ]' 10 && [ "$(tr '\n' '|' < "$T/docs/recovered.md")" = "# Draft||unsaved words kept" ] \
  && pass "Ctrl+S saved it as a new file with the recovered text" || fail "recovered.md: $(tr '\n' '|' < "$T/docs/recovered.md" 2>/dev/null || echo missing)"
until_ok '[ "$(tabs | head -1)" = "$T/docs/recovered.md true" ]' 5 && pass "the tab is that file now, saved" || fail "the first tab: $(tabs | head -1)"
until_ok '! ls "$DATA/Backup" | grep -q "untitled-$GID.md$"' 5 && pass "and its backup is gone" || fail "the untitled backup stayed after the save"
end
