#!/bin/sh
# Installs DPM for the current user. No sudo, no network.
#   - copies the program to   ~/.local/share/dpm-app/
#   - adds it to the app menu ~/.local/share/applications/dpm.desktop
# Your vault is NOT kept in the program folder. An installed copy keeps its data in
# ~/.local/share/dpm (or $XDG_DATA_HOME/dpm), and this script never touches that folder.
# Running it again simply updates the program.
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
APP_DIR="$HOME/.local/share/dpm-app"
MENU_DIR="$HOME/.local/share/applications"
DESKTOP_FILE="$MENU_DIR/dpm.desktop"
DATA_DIR="${XDG_DATA_HOME:-$HOME/.local/share}/dpm"

if [ ! -f "$SRC/dpm" ]; then
    echo "The program file 'dpm' is not beside this script. Unpack the whole archive first." >&2
    exit 1
fi

# The menu entry holds the program's full path. A few characters cannot be written there safely.
case "$APP_DIR" in
    *\"*|*\\*|*\`*|*\$*|*%*|*"
"*)
        echo "Your home folder path contains a character (\" \\ \` \$ % or a line break) that a menu entry cannot hold." >&2
        echo "Nothing was installed. You can still run DPM directly:  chmod +x dpm && ./dpm" >&2
        exit 1
        ;;
esac

mkdir -p "$APP_DIR" "$MENU_DIR"
chmod 700 "$APP_DIR"

# Copy under a temporary name and rename, so updating works even while DPM is running.
cp "$SRC/dpm" "$APP_DIR/dpm.new"
chmod 755 "$APP_DIR/dpm.new"
mv -f "$APP_DIR/dpm.new" "$APP_DIR/dpm"

if [ -f "$SRC/dpm.png" ]; then
    cp "$SRC/dpm.png" "$APP_DIR/dpm.png"
    chmod 644 "$APP_DIR/dpm.png"
fi
if [ -f "$SRC/README.txt" ]; then
    cp "$SRC/README.txt" "$APP_DIR/README.txt"
    chmod 644 "$APP_DIR/README.txt"
fi

# This marker tells DPM that it is an installed copy: data goes to the data folder, not beside the program.
: > "$APP_DIR/.dpm-installed"

cat > "$DESKTOP_FILE.new" <<EOF
[Desktop Entry]
Type=Application
Version=1.0
Name=DPM
GenericName=Password Manager
Comment=Offline password vault
Exec="$APP_DIR/dpm"
Icon=$APP_DIR/dpm.png
Terminal=false
Categories=Utility;Security;
StartupWMClass=dpm
EOF
chmod 644 "$DESKTOP_FILE.new"
mv -f "$DESKTOP_FILE.new" "$DESKTOP_FILE"

# Lets the app menu notice the new entry sooner. Optional; it is fine if the tool is missing.
if command -v update-desktop-database >/dev/null 2>&1; then
    update-desktop-database "$MENU_DIR" >/dev/null 2>&1 || true
fi

echo "DPM is installed."
echo
echo "  Program    : $APP_DIR/dpm"
echo "  Menu entry : $DESKTOP_FILE"
echo "  Your data  : $DATA_DIR   (vault.dpm, settings.json, backups)"
if [ -d "$DATA_DIR" ]; then
    echo "               This folder already exists and was left exactly as it is."
else
    echo "               DPM creates this folder the first time it starts."
fi
if [ -d "$APP_DIR/data" ]; then
    echo
    echo "  NOTE: there is an older data folder at $APP_DIR/data."
    echo "        The installed DPM does not use it. If your vault is in there, copy"
    echo "        $APP_DIR/data/vault.dpm to $DATA_DIR/ while DPM is closed."
fi
echo
echo "Start it: open the app overview (Super key), type DPM, press Enter."
echo "If it is not listed yet, log out and in once, or start it with:  \"$APP_DIR/dpm\""
echo
echo "To uninstall (your vault stays where it is):"
echo "  rm -rf \"$APP_DIR\" \"$DESKTOP_FILE\""
