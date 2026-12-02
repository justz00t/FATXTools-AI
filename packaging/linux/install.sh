#!/bin/sh
# Installs FATXTools for the current user (~/.local) or, with --system, for all users (/usr/local).
set -e
here="$(cd "$(dirname "$0")" && pwd)"
if [ "$1" = "--system" ]; then prefix=/usr/local; else prefix="$HOME/.local"; fi
install -Dm755 "$here/fatxtools" "$prefix/bin/fatxtools"
install -Dm755 "$here/fatxtools-gui" "$prefix/bin/fatxtools-gui"
install -Dm644 "$here/fatxtools.png" "$prefix/share/icons/hicolor/256x256/apps/fatxtools.png"
install -Dm644 "$here/fatxtools.desktop" "$prefix/share/applications/fatxtools.desktop"
command -v update-desktop-database >/dev/null 2>&1 && update-desktop-database "$prefix/share/applications" || true
echo "Installed to $prefix. Start \"FATXTools\" from the application menu or run fatxtools-gui."
echo "Reading drives directly needs root or membership in the 'disk' group."
