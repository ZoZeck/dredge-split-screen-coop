#!/bin/bash
# snap.sh <url> <out.png> <w> <h>
"/c/Program Files (x86)/Microsoft/Edge/Application/msedge.exe" --headless=new --disable-gpu --hide-scrollbars --force-device-scale-factor=1 --window-size=$3,$4 --virtual-time-budget=4000 --user-data-dir="$(dirname "$0")/../local/edgeprof" --screenshot="$2" "$1" >/dev/null 2>&1
