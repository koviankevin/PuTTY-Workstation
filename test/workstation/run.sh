#!/bin/sh
# From the repository root on Linux, run: sh test/workstation/run.sh
# Needs xvfb-run, xauth, xdotool, Wine, MinGW-w64, Python, Pillow and Paramiko.
set -eu
if [ "${1-}" != --inside-xvfb ]; then
    exec xvfb-run -a -s '-screen 0 1280x860x24 -nolisten tcp' sh "$0" --inside-xvfb
fi
export TEST_DISPLAY="$DISPLAY"
export WINEPREFIX="$(mktemp -d "$PWD/workstation-test-XXXXXXXX")"
export WINELOADER="${WINELOADER:-$(command -v wine)}"
export TEST_CLIPBOARD="$WINEPREFIX/fixture.exe"
export TEST_PUTTY="${TEST_PUTTY:-$PWD/build/putty.exe}"
echo "Disposable test prefix is $WINEPREFIX"
x86_64-w64-mingw32-gcc -o "$TEST_CLIPBOARD" test/workstation/clipboard.c -lgdi32
site='HKCU\Software\SimonTatham\PuTTY\Sessions\Research-Linux'
"$WINELOADER" reg add "$site" /v Present /t REG_DWORD /d 1 /f
"$WINELOADER" reg add "$site" /v WorkstationLaunch /t REG_DWORD /d 4 /f
"$WINELOADER" reg add "$site" /v WorkstationPaste /t REG_DWORD /d 2 /f
for mode in ok profile decline nosftp refuse writefail; do
    python3 test/workstation/transfer.py "$mode"
    sleep 1
done
