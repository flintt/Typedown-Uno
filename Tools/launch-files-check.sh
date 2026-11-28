#!/bin/bash
# Several files on the command line each open in a tab of their own, in their order, every one with its file's text: at a
# fresh start (Typedown.Uno a.md b.md ...), handed over to the app running (a second launch, SingleInstance) and handed
# over while it is still starting. Before, a start with 3 files or more gave the tabs a.md c.md b.md, the rest lost.
#
# Runs under Xvfb + xfwm4 in an isolated profile, in English (files opened in a tab): for 2 to 8 files, each count
# REPS times (3): the app started with the files; started with none, then a second launch with the files; started with
# none and the second launch as soon as the first listens for one (its single-instance socket there), its window still
# coming up. The tabs read through typedownctl (CTL, or build Typedown.Cli first), their files and order compared with
# those given and each tab's text with its file's. Needs Xvfb, xfwm4, python3.
#
#   [CTL=typedownctl] [REPS=3] Tools/launch-files-check.sh [path to Typedown.Uno] [display number]
set -u
HERE=$(cd "$(dirname "$0")/.." && pwd)
UNO=${1:-$HERE/Typedown.Uno/bin/Debug/net9.0-desktop/Typedown.Uno}
D=${2:-88}
REPS=${REPS:-3}
CTL=${CTL:-"${DOTNET:-$HOME/.dotnet/dotnet} $HERE/Typedown.Cli/bin/Debug/net9.0/typedownctl.dll"}
T=$(mktemp -d /tmp/typedown-launch-files.XXXXXX)
stop_app() {
  if [ -n "${APP:-}" ]; then kill "$APP" 2>/dev/null; for _ in $(seq 1 30); do kill -0 "$APP" 2>/dev/null || break; sleep 0.5; done; kill -9 "$APP" 2>/dev/null; wait "$APP" 2>/dev/null; fi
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
NAMES="alpha bravo charlie delta echo foxtrot golf hotel"
for n in $NAMES; do printf '# %s\n\nText of %s, written for this run.\n' "$n" "$n" > "$T/docs/$n.md"; done
( cd "$T/docs" && md5sum *.md > "$T/sums.before" )
settings() { printf '{ "AllowLocalAutomation": true, "FileStartupAction": 0, "FolderStartupAction": 0, "Language": "en", "AutoSave": false, "OpenFilesInNewTab": true }' > "$T/data/Typedown.Uno/settings.json"; }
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
# The documents of every window: "<name> <id>" a line, in tab order (untitled for a document with no file).
docs() { ctl documents 2>/dev/null | python3 -c 'import json,os,sys; [print((os.path.basename(d["path"]) if d.get("path") else "untitled"), d["documentId"]) for d in json.load(sys.stdin)["documents"]]'; }
names() { docs | awk '{print $1}' | tr '\n' ' ' | sed 's/ $//'; }
text_of() { ctl get "$1" --latest --text 2>/dev/null | python3 -c 'import json,sys; sys.stdout.write(json.load(sys.stdin)["text"])'; }
# Each tab's text the same as its file's (the trailing line ends aside).
texts_ok() {
  local bad=""
  while read -r name id; do
    [ "$name" = untitled ] && continue
    [ "$(text_of "$id")" = "$(cat "$T/docs/$name")" ] || bad="$bad $name"
  done < <(docs)
  [ -z "$bad" ] || { echo "texts differ:$bad"; return 1; }
}
start_app() { # files...
  settings; rm -f "$SOCK"; : > "$T/app.log"
  "$UNO" "$@" >> "$T/app.log" 2>&1 & APP=$!
  for _ in $(seq 1 60); do [ -S "$SOCK" ] && break; sleep 0.5; done
  # The startup's documents staged: the first document in, the window's tab bar drawn.
  until_ok 'docs | grep -q .' 30
}
runs=0; lost=0
for count in 2 3 4 5 6 7 8; do
  want=$(echo $NAMES | tr ' ' '\n' | head -n "$count" | sed 's/$/.md/' | tr '\n' ' ' | sed 's/ $//')
  files=(); for n in $want; do files+=("$T/docs/$n"); done
  for rep in $(seq 1 "$REPS"); do
    # 1. A fresh start with the files.
    runs=$((runs + 1))
    start_app "${files[@]}"
    until_ok '[ "$(names)" = "$want" ]' 20
    sleep 1
    got=$(names)
    if [ "$got" = "$want" ] && t=$(texts_ok); then pass "start with $count files (run $rep): $count tabs, each with its file's text"
    else lost=$((lost + 1)); fail "start with $count files (run $rep): the tabs are '$got' ${t:-}"; cp "$T/app.log" "$T/start-$count-$rep.log"; fi
    stop_app
    # 2. Started with none (one untitled tab), then a second launch with the files: they join it, the untitled tab used.
    runs=$((runs + 1))
    start_app
    until_ok '[ "$(names)" = untitled ]' 20
    sleep 1
    timeout 30 "$UNO" "${files[@]}" >> "$T/handoff.log" 2>&1
    until_ok '[ "$(names)" = "$want" ]' 20
    sleep 1
    got=$(names)
    if [ "$got" = "$want" ] && t=$(texts_ok); then pass "hand-off of $count files (run $rep): $count tabs, each with its file's text"
    else lost=$((lost + 1)); fail "hand-off of $count files (run $rep): the tabs are '$got' ${t:-}"; cp "$T/app.log" "$T/handoff-$count-$rep.log"; fi
    stop_app
    # 3. Started with none, and the second launch as soon as the first takes hand-offs: its window still starting.
    runs=$((runs + 1))
    settings; rm -f "$SOCK" "$T/run/typedown-$(id -un).sock"; : > "$T/app.log"
    "$UNO" >> "$T/app.log" 2>&1 & APP=$!
    until_ok '[ -S "$T/run/typedown-$(id -un).sock" ]' 30
    timeout 30 "$UNO" "${files[@]}" >> "$T/handoff.log" 2>&1
    for _ in $(seq 1 60); do [ -S "$SOCK" ] && break; sleep 0.5; done
    until_ok '[ "$(names)" = "$want" ]' 20
    sleep 1
    got=$(names)
    if [ "$got" = "$want" ] && t=$(texts_ok); then pass "hand-off of $count files while starting (run $rep): $count tabs, each with its file's text"
    else lost=$((lost + 1)); fail "hand-off of $count files while starting (run $rep): the tabs are '$got' ${t:-}"; cp "$T/app.log" "$T/early-$count-$rep.log"; fi
    stop_app
  done
done
echo "launches: $runs, with a file lost or wrong: $lost"
( cd "$T/docs" && md5sum *.md > "$T/sums.after" )
cmp -s "$T/sums.before" "$T/sums.after" && pass "no file written" || fail "files changed on disk"
end
