#!/bin/bash
# The main window comes back where it was: moved and sized, then closed with its close button, it starts again at that
# place and size; maximized and closed, it starts maximized, and un-maximized goes back to where it was before; ended
# without a close (SIGTERM) a second after a move, it has that place still; a place saved that is on no screen now (a
# monitor unplugged) brings it up on the screen; a second window (Ctrl+Shift+N) comes 8 px lower right of the first, not
# on top of it.
#
# Runs under Xvfb + xfwm4 in an isolated profile, in English, the window moved and sized as a drag ends up (xdotool
# windowmove, windowsize), closed as its close button does (WM_DELETE_WINDOW, as windows-check.sh), maximized and
# un-maximized through the window manager (_NET_WM_STATE, as its title bar's button asks); its place from xdotool
# getwindowgeometry, its state from xprop; the saved place read and set in settings.json with python3. Needs Xvfb,
# xfwm4, xdotool, xprop, xwininfo, python3.
#
#   [CTL=typedownctl] Tools/window-placement-check.sh [path to Typedown.Uno] [display number]
set -u
HERE=$(cd "$(dirname "$0")/.." && pwd)
UNO=${1:-$HERE/Typedown.Uno/bin/Debug/net9.0-desktop/Typedown.Uno}
D=${2:-94}
CTL=${CTL:-"${DOTNET:-$HOME/.dotnet/dotnet} $HERE/Typedown.Cli/bin/Debug/net9.0/typedownctl.dll"}
T=$(mktemp -d /tmp/typedown-placement.XXXXXX)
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
printf '# Note\n\nSome text.\n' > "$T/docs/note.md"
SETTINGS=$T/data/Typedown.Uno/settings.json
printf '{ "AllowLocalAutomation": true, "FileStartupAction": 0, "FolderStartupAction": 0, "Language": "en", "AutoSave": false }' > "$SETTINGS"
SW=1400 SH=900
Xvfb ":$D" -screen 0 ${SW}x${SH}x24 >/dev/null 2>&1 & XV=$!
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
wins() { xdotool search --onlyvisible --name " - Typedown" 2>/dev/null | sort; }
start_app() {
  rm -f "$SOCK"
  echo "---- start" >> "$LOG"
  "$UNO" "$T/docs/note.md" >> "$LOG" 2>&1 & APP=$!
  for _ in $(seq 1 60); do [ -S "$SOCK" ] && break; sleep 0.5; done
  until_ok 'ctl documents 2>/dev/null | grep -q note.md' 30 || { tail -30 "$LOG"; fail "note.md not open through typedownctl (CTL built? the app up?)"; end; }
  until_ok '[ -n "$(wins)" ]' 10 || { fail "no window"; end; }
  # Put back a moment after it comes up (its X11 window found first).
  sleep 3
  MAIN=$(wins | head -1)
}
# The window's place and size, as "X Y WIDTH HEIGHT".
geom() { eval "$(xdotool getwindowgeometry --shell "${1:-$MAIN}" 2>/dev/null)"; echo "$X $Y $WIDTH $HEIGHT"; }
# Two geometries within a few pixels of each other (the window manager's frame), each number.
near() { python3 -c 'import sys; a, b = sys.argv[1].split(), sys.argv[2].split(); sys.exit(0 if len(a) == len(b) == 4 and all(abs(int(x) - int(y)) <= int(sys.argv[3]) for x, y in zip(a, b)) else 1)' "$1" "$2" "${3:-3}"; }
# The window's frame on the screen, as "X Y WIDTH HEIGHT": where X has the window (xwininfo) and what the window
# manager's frame adds round it (_NET_FRAME_EXTENTS). xdotool's numbers are its own: the same each time, not the screen's.
frame() {
  local info ext l r t b
  info=$(xwininfo -id "${1:-$MAIN}" 2>/dev/null)
  ext=$(xprop -id "${1:-$MAIN}" _NET_FRAME_EXTENTS 2>/dev/null | grep -o '[0-9, ]*$' | tr -d ' ')
  IFS=, read -r l r t b <<< "${ext:-0,0,0,0}"
  local ax ay w h
  ax=$(echo "$info" | awk -F: '/Absolute upper-left X/ { print $2 + 0 }'); ay=$(echo "$info" | awk -F: '/Absolute upper-left Y/ { print $2 + 0 }')
  w=$(echo "$info" | awk -F: '/^ *Width/ { print $2 + 0 }'); h=$(echo "$info" | awk -F: '/^ *Height/ { print $2 + 0 }')
  echo "$((ax - l)) $((ay - t)) $((w + l + r)) $((h + t + b))"
}
maximized() { xprop -id "${1:-$MAIN}" _NET_WM_STATE 2>/dev/null | grep -q _NET_WM_STATE_MAXIMIZED_VERT && xprop -id "${1:-$MAIN}" _NET_WM_STATE 2>/dev/null | grep -q _NET_WM_STATE_MAXIMIZED_HORZ; }
# As the close button does (WM_DELETE_WINDOW), or as its maximize button asks the window manager (_NET_WM_STATE).
xsend() { python3 - "$@" <<'PY'
import ctypes, sys
x = ctypes.cdll.LoadLibrary("libX11.so.6")
x.XOpenDisplay.restype = ctypes.c_void_p
x.XInternAtom.restype = ctypes.c_ulong
x.XInternAtom.argtypes = [ctypes.c_void_p, ctypes.c_char_p, ctypes.c_int]
x.XDefaultRootWindow.restype = ctypes.c_ulong
x.XDefaultRootWindow.argtypes = [ctypes.c_void_p]
d = x.XOpenDisplay(None)
what, w = sys.argv[1], int(sys.argv[2], 0)
class Ev(ctypes.Structure):
    _fields_ = [("type", ctypes.c_int), ("serial", ctypes.c_ulong), ("send_event", ctypes.c_int), ("display", ctypes.c_void_p),
                ("window", ctypes.c_ulong), ("message_type", ctypes.c_ulong), ("format", ctypes.c_int), ("data", ctypes.c_long * 5), ("pad", ctypes.c_long * 12)]
x.XSendEvent.argtypes = [ctypes.c_void_p, ctypes.c_ulong, ctypes.c_int, ctypes.c_long, ctypes.c_void_p]
atom = lambda name: x.XInternAtom(d, name, 0)
if what == "close":
    e = Ev(type=33, window=w, message_type=atom(b"WM_PROTOCOLS"), format=32)
    e.data[0] = atom(b"WM_DELETE_WINDOW")
    x.XSendEvent(d, w, 0, 0, ctypes.byref(e))
else:
    e = Ev(type=33, send_event=1, window=w, message_type=atom(b"_NET_WM_STATE"), format=32)
    e.data[0], e.data[1], e.data[2], e.data[3] = (1 if what == "maximize" else 0), atom(b"_NET_WM_STATE_MAXIMIZED_VERT"), atom(b"_NET_WM_STATE_MAXIMIZED_HORZ"), 2
    x.XSendEvent(d, x.XDefaultRootWindow(d), 0, (1 << 20) | (1 << 19), ctypes.byref(e))
x.XFlush(d)
PY
}
close_app() {
  xsend close "$MAIN"
  for _ in $(seq 1 30); do kill -0 "$APP" 2>/dev/null || break; sleep 0.5; done
  kill -0 "$APP" 2>/dev/null && { fail "the close button's message did not end the app"; stop_app; }
  wait "$APP" 2>/dev/null; APP=
}
saved() { python3 -c 'import json,sys; s = json.load(open(sys.argv[1], encoding="utf-8")); print(s.get("WindowBounds"), s.get("WindowMaximized"))' "$SETTINGS" 2>/dev/null; }
set_saved() { python3 -c 'import json,sys; p = sys.argv[1]; s = json.load(open(p, encoding="utf-8")); s["WindowBounds"] = json.loads(sys.argv[2]); s["WindowMaximized"] = False; json.dump(s, open(p, "w", encoding="utf-8"), indent=2)' "$SETTINGS" "$1"; }

# 1. Moved and sized, closed with its close button: started again at that place and size.
start_app
xdotool windowsize "$MAIN" 900 600; sleep 0.5
xdotool windowmove "$MAIN" 160 120; sleep 1.5
PLACE=$(geom)
[ "$(echo "$PLACE" | cut -d' ' -f3-)" = "900 600" ] || fail "the window not sized as asked: $PLACE"
close_app
echo "   saved: $(saved)"
start_app
AGAIN=$(geom)
near "$AGAIN" "$PLACE" && pass "moved and sized, closed: started again where it was, its size ($AGAIN; it was $PLACE)" \
  || fail "started again at $AGAIN, it was closed at $PLACE (saved: $(saved)); the log: $(grep 'window placement' "$LOG" | tail -2)"

# 2. Moved, then ended without a close a couple of seconds later (SIGTERM, a session ending): that place kept.
xdotool windowmove "$MAIN" 260 180; sleep 3.5
PLACE=$(geom)
stop_app
start_app
AGAIN=$(geom)
near "$AGAIN" "$PLACE" && pass "moved, the app ended without a close: started again where it was ($AGAIN)" || fail "after a SIGTERM started at $AGAIN, it was at $PLACE (saved: $(saved))"

# 3. Maximized, closed: started again maximized; un-maximized, where it was before.
NORMAL=$(geom)
xsend maximize "$MAIN"
until_ok maximized 5 || fail "the window manager did not maximize the window"
sleep 1
close_app
echo "   saved: $(saved)"
start_app
until_ok maximized 6 && pass "maximized, closed: started again maximized ($(geom))" || fail "not maximized after the restart: $(xprop -id "$MAIN" _NET_WM_STATE 2>&1) (saved: $(saved))"
xsend restore "$MAIN"
until_ok '! maximized' 5 || fail "the window manager did not un-maximize it"
sleep 1
UNMAX=$(geom)
near "$UNMAX" "$NORMAL" && pass "un-maximized: back where it was before it was maximized ($UNMAX)" || fail "un-maximized at $UNMAX, it was $NORMAL before it was maximized"
sleep 2.5
close_app

# 4. A place on no screen now (a monitor unplugged): on the screen, all of its title bar reachable.
set_saved '[3000, 2000, 900, 600]'
start_app
read -r GX GY GW GH <<< "$(frame)"
[ "$GX" -ge 0 ] && [ "$GY" -ge 0 ] && [ $((GX + GW)) -le $SW ] && [ $((GY + GH)) -le $SH ] && [ "$GW" -ge 900 ] \
  && pass "saved at 3000,2000 on a ${SW}x${SH} screen: shown on it, its frame too ($GX $GY $GW $GH)" || fail "saved off the screen: its frame at $GX $GY $GW $GH on a ${SW}x${SH} screen"
close_app
set_saved '[-5000, 100, 30, 20]'
start_app
read -r GX GY GW GH <<< "$(frame)"
[ "$GX" -ge 0 ] && [ "$GW" -ge 400 ] && [ "$GH" -ge 290 ] && pass "saved left of the screen and 30 x 20: on the screen at a usable size ($GX $GY $GW $GH)" \
  || fail "saved at -5000,100 30 x 20: the window at $GX $GY $GW $GH"

# 5. A second window (Ctrl+Shift+N): 8 px lower right of the first, its size; the first where it was.
xdotool windowsize "$MAIN" 900 600; sleep 0.5
xdotool windowmove "$MAIN" 200 150; sleep 1
FIRST=$(geom)
xdotool windowactivate --sync "$MAIN" 2>/dev/null; sleep 0.5
xdotool mousemove --window "$MAIN" 450 300 click 1; sleep 0.5
xdotool key ctrl+shift+n
until_ok '[ "$(wins | wc -l)" -ge 2 ]' 15 || { fail "Ctrl+Shift+N: no second window"; end; }
SECOND_W=$(comm -13 <(echo "$MAIN") <(wins) | head -1)
sleep 4
SECOND=$(geom "$SECOND_W")
read -r FX FY FW FH <<< "$FIRST"
near "$SECOND" "$((FX + 8)) $((FY + 8)) $FW $FH" 2 && pass "a second window: 8 px lower right of the first, its size ($SECOND; the first $FIRST)" \
  || fail "the second window at $SECOND, the first at $FIRST (expected 8 px lower right)"
near "$(geom)" "$FIRST" && pass "the first window stayed where it was" || fail "the first window moved to $(geom)"
xsend close "$SECOND_W"; sleep 2

grep -q "unhandled" "$LOG" && fail "an unhandled exception in the log: $(grep unhandled "$LOG" | head -1)"
end
