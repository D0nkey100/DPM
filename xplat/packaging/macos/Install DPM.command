#!/bin/bash
# Installs DPM for the current user on macOS. No sudo, no network.
#   - copies DPM.app to ~/Applications
#   - removes the "downloaded file" quarantine mark from that copy
#   - gives the app a local ("ad-hoc") signature, which Apple Silicon Macs require before any program may run
# Your vault is NOT kept inside the app. It lives in ~/Library/Application Support/DPM,
# and this script never touches that folder. Running it again simply updates the app.
set -eu

if [ "$(id -u)" -eq 0 ]; then
    echo "Please run this as your normal user, without sudo." >&2
    exit 1
fi
if [ -z "${HOME:-}" ] || [ ! -d "$HOME" ]; then
    echo "Your home folder could not be found (HOME is not set)." >&2
    exit 1
fi

SRC="$(cd "$(dirname "$0")" && pwd)"
APP_SRC="$SRC/DPM.app"
DEST_DIR="$HOME/Applications"
APP="$DEST_DIR/DPM.app"
BIN="$APP/Contents/MacOS/dpm"
DATA_DIR="$HOME/Library/Application Support/DPM"

if [ ! -f "$APP_SRC/Contents/MacOS/dpm" ]; then
    echo "DPM.app is not beside this script. Unpack the whole archive first." >&2
    exit 1
fi

WANT="$(/usr/bin/file -b "$APP_SRC/Contents/MacOS/dpm" 2>/dev/null || true)"
HAVE="$(uname -m)"
case "$HAVE" in
    arm64)  case "$WANT" in *arm64*) ;; *) echo "Note: this Mac has an Apple chip, but this is the Intel build of DPM. It can only run through Rosetta. The arm64 archive is the right one." ;; esac ;;
    x86_64) case "$WANT" in *x86_64*) ;; *) echo "This Mac has an Intel chip, but this is the Apple-chip build of DPM. It cannot run here. Use the x64 archive." >&2; exit 1 ;; esac ;;
esac

mkdir -p "$DEST_DIR"

# Replace an older copy of the app (only the app itself; no data is stored inside it).
if [ -e "$APP" ]; then
    rm -rf "$APP"
fi
cp -R "$APP_SRC" "$APP"
chmod 755 "$BIN"

# Remove the quarantine mark and any other extended attributes; leftovers of that kind make signing fail.
/usr/bin/xattr -cr "$APP" 2>/dev/null || true
/usr/bin/xattr -dr com.apple.quarantine "$APP" 2>/dev/null || true

SIGNED=no
if command -v codesign >/dev/null 2>&1; then
    if SIGN_OUT="$(codesign --force --deep --sign - "$APP" 2>&1)"; then
        if codesign --verify --deep "$APP" >/dev/null 2>&1; then
            SIGNED=yes
        fi
    else
        echo "Signing the app failed:" >&2
        echo "$SIGN_OUT" >&2
    fi
else
    echo "The 'codesign' tool was not found on this Mac." >&2
    echo "It normally comes with macOS. If it is missing, install Apple's Command Line Tools by running" >&2
    echo "    xcode-select --install" >&2
    echo "(that step needs the internet and is Apple's installer, not DPM), then run this script again." >&2
fi

echo
echo "DPM was copied to: $APP"
if [ "$SIGNED" = yes ]; then
    echo "It was given a local signature, so this Mac will let it run."
else
    echo "WARNING: it could NOT be signed. On a Mac with an Apple chip it will not start until that works."
fi
echo "Your data: $DATA_DIR   (vault.dpm, settings.json, backups)"
if [ -d "$DATA_DIR" ]; then
    echo "           This folder already exists and was left exactly as it is."
else
    echo "           DPM creates this folder the first time it starts."
fi
echo
echo "Start it: open Finder > Go > Home > Applications and double-click DPM."
echo "If macOS says it cannot check the app: open System Settings > Privacy & Security,"
echo "scroll down, and press \"Open Anyway\" next to DPM. That is needed once."
echo
echo "To uninstall (your vault stays where it is): drag $APP to the Bin."
echo
echo "You can close this window."
