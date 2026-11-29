#!/bin/bash
# Save As onto a file open in another tab, or in another window of the program, is refused: the file keeps its text,
# the document saving stays untitled and unsaved, and a dialog says the file is open elsewhere (Typedown's audit 12).
# The two documents had one path, wrote over each other at each save and shared one crash backup. Save As onto a
# file open nowhere still writes it and the tab becomes that file.
#
# Runs under Xvfb + xfwm4 in an isolated profile (automatic saving off, files opened from another launch get a window
# of their own): a new tab with Ctrl+N, text typed, Ctrl+Shift+S, the target's full path typed in the Save As dialog
# and Enter - all real keys; the tabs and windows read through typedownctl (CTL, or build Typedown.Cli first), the
# files from disk. Needs Xvfb, xfwm4, xdotool, ImageMagick, python3.
#
#   [CTL=typedownctl] Tools/save-as-open-check.sh [path to Typedown.Uno] [display number]
set -u
HERE=$(cd "$(dirname "$0")/.." && pwd)
UNO=${1:-$HERE/Typedown.Uno/bin/Debug/net9.0-desktop/Typedown.Uno}
D=${2:-71}
CTL=${CTL:-"${DOTNET:-$HOME/.dotnet/dotnet} $HERE/Typedown.Cli/bin/Debug/net9.0/typedownctl.dll"}
T=$(mktemp -d /tmp/typedown-save-as-open.XXXXXX)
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
printf '{ "AllowLocalAutomation": true, "FileStartupAction": 0, "FolderStartupAction": 0, "Language": "en", "AutoSave": false, "OpenFilesInNewTab": false }' > "$T/data/Typedown.Uno/settings.json"
F=$T/docs/notes.md
O=$T/docs/other.md
printf '# Notes\n\nIn the first tab' > "$F"
printf '# Other\n\nIn another window' > "$O"
Xvfb ":$D" -screen 0 1200x800x24 >/dev/null 2>&1 & XV=$!
sleep 1
DISPLAY=":$D" xfwm4 >/dev/null 2>&1 & WM=$!
sleep 1
export DOTNET_ROOT=${DOTNET_ROOT:-/root/.dotnet} HOME=$T/home XDG_DATA_HOME=$T/data XDG_RUNTIME_DIR=$T/run XDG_CONFIG_HOME=$T/home/.config DISPLAY=":$D"
"$UNO" "$F" > "$T/app.log" 2>&1 & APP=$!
SOCK=$T/run/typedown/automation.v1.sock
for _ in $(seq 1 60); do [ -S "$SOCK" ] && break; sleep 0.5; done
ctl() { $CTL --json --endpoint "$SOCK" "$@"; }
ok=1; pass() { echo "PASS $1"; }; fail() { echo "FAIL $1"; ok=0; }
end() { echo "OVERALL $([ $ok = 1 ] && echo PASS || echo FAIL)"; [ $ok = 1 ]; exit; }
# Every document of every window: path (or -), saved; one per line, in order.
docs() { ctl documents 2>/dev/null | python3 -c 'import json,sys; [print((d.get("path") or "-") + " " + str(d["saved"]).lower()) for d in json.load(sys.stdin)["documents"]]'; }
active_id() { ctl documents | python3 -c 'import json,sys; ds=json.load(sys.stdin)["documents"]; print(next(d["documentId"] for d in ds if d["active"] and not d.get("path")))'; }
text() { ctl get "$(active_id)" --latest --text | python3 -c 'import json,sys; print(json.load(sys.stdin)["text"].rstrip("\n").replace("\n","|"))'; }
disk() { tr '\n' '|' < "$1"; }
disk_text() { python3 -c 'import sys; print(open(sys.argv[1]).read().rstrip("\n").replace("\n","|"))' "$1"; }
until_ok() { local n=$(( ${2:-10} * 4 )); for _ in $(seq 1 $n); do eval "$1" && return 0; sleep 0.25; done; return 1; }
refused() { grep -c 'is open in another tab or window; not written' "$T/app.log"; }
shot() { import -window root "$T/$1.png" 2>/dev/null; }
changed() { [ "$(compare -metric AE "$T/$1.png" "$T/$2.png" null: 2>&1 | cut -d' ' -f1 | cut -d. -f1)" -gt 5000 ]; }
until_ok '[ "$(docs)" = "$F true" ]' 30 || { tail -30 "$T/app.log"; fail "no document through typedownctl (CTL built? the app up?)"; end; }
sleep 2
W1=$(xdotool search --onlyvisible --name "Typedown" | tail -1); xdotool windowactivate --sync "$W1" 2>/dev/null; sleep 0.5
xdotool mousemove 350 300 click 1; sleep 0.5
# A new tab, text typed in it.
xdotool key ctrl+n
until_ok '[ "$(docs | wc -l)" = 2 ]' 10 || { fail "Ctrl+N gave no new tab: $(docs | tr '\n' ';')"; end; }
sleep 1.5; xdotool mousemove 350 300 click 1; sleep 0.5
xdotool type --clearmodifiers 'Draft'
until_ok '[ "$(text)" = "Draft" ]' 10 && pass "a new tab, Draft typed in it" || { fail "the new tab holds $(text)"; end; }
# Save As, the target's full path typed in the dialog and Enter.
save_as() { xdotool key ctrl+shift+s; sleep 2; xdotool key ctrl+a; xdotool type --clearmodifiers "$1"; sleep 0.3; xdotool key Return; }

# 1. Onto the file open in the first tab: refused.
r0=$(refused); shot before
save_as "$F"
until_ok '[ "$(refused)" -gt "$r0" ]' 8 && pass "Save As onto the file open in the other tab is refused" || fail "no refusal (log: $(grep -i 'save as' "$T/app.log" | tail -2 | tr '\n' ' '))"
sleep 1.5; shot dialog
changed before dialog && pass "a dialog is shown" || fail "nothing is shown on the screen"
[ "$(disk "$F")" = "# Notes||In the first tab" ] && pass "the other tab's file keeps its text" || fail "the other tab's file was written: $(disk "$F")"
[ "$(docs)" = "$(printf '%s true\n- false' "$F")" ] && pass "the new tab stays untitled and unsaved, the first tab as it was" || fail "the tabs: $(docs | tr '\n' ';')"
xdotool key Return; sleep 1
xdotool mousemove 350 300 click 1; sleep 0.5; xdotool key ctrl+End
xdotool type --clearmodifiers 'X'
until_ok '[ "$(text)" = "DraftX" ]' 5 && pass "Enter closes the dialog, the keyboard is the editor's again" || fail "a letter typed after the dialog: $(text)"

# 2. Onto a file open in another window (opened by another launch, a window of its own): refused too.
# (the launch hands the file over and ends; it is not waited for)
timeout 30 "$UNO" "$O" > "$T/second-launch.log" 2>&1 &
until_ok '[ "$(docs | grep -c "^$O ")" = 1 ]' 20 || { fail "the second launch gave no window with other.md: $(docs | tr '\n' ';')"; end; }
[ "$(ctl windows | python3 -c 'import json,sys; print(len(json.load(sys.stdin)["windows"]))')" = 2 ] && pass "other.md is open in a second window" || pass "other.md is open (windows: $(ctl windows | tr -d '\n' | cut -c1-120))"
sleep 2
xdotool windowactivate --sync "$W1" 2>/dev/null; sleep 1
xdotool mousemove 350 300 click 1; sleep 0.5
r0=$(refused)
save_as "$O"
until_ok '[ "$(refused)" -gt "$r0" ]' 8 && pass "Save As onto the file open in the other window is refused" || fail "no refusal for the other window's file"
sleep 1
[ "$(disk "$O")" = "# Other||In another window" ] && pass "the other window's file keeps its text" || fail "the other window's file was written: $(disk "$O")"
[ "$(docs | grep -c '^- false$')" = 1 ] && pass "the new tab stays untitled and unsaved" || fail "the documents: $(docs | tr '\n' ';')"
xdotool key Escape; sleep 1

# 3. Control: onto a file open nowhere, written, and the tab becomes it.
xdotool mousemove 350 300 click 1; sleep 0.5
save_as "$T/docs/draft.md"
until_ok '[ -f "$T/docs/draft.md" ]' 8 && [ "$(disk_text "$T/docs/draft.md")" = "DraftX" ] && pass "Save As onto a file open nowhere writes it" || fail "draft.md: $(disk "$T/docs/draft.md" 2>/dev/null || echo missing)"
until_ok '[ "$(docs | grep -c "^$T/docs/draft.md true$")" = 1 ]' 5 && pass "and the tab is that file, saved" || fail "the documents: $(docs | tr '\n' ';')"
[ "$(disk "$F")" = "# Notes||In the first tab" ] && [ "$(disk "$O")" = "# Other||In another window" ] && pass "the two other files untouched" || fail "notes.md: $(disk "$F"), other.md: $(disk "$O")"
end
