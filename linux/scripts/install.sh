#!/usr/bin/env bash
# Installs Benson for the current user (no root needed):
#   app files   ~/.local/lib/benson/
#   command     ~/.local/bin/benson
#   app menu    ~/.local/share/applications/benson.desktop
# Run ./install.sh --uninstall to remove them. Your settings in ~/.local/share/Benson are kept.
set -euo pipefail

SRC="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
DATA="${XDG_DATA_HOME:-$HOME/.local/share}"
LIB="$HOME/.local/lib/benson"
BIN="$HOME/.local/bin"
APPS="$DATA/applications"
ICONS="$DATA/icons/hicolor/512x512/apps"

if [ "${1:-}" = "--uninstall" ]; then
  rm -rf "$LIB"
  rm -f "$BIN/benson" "$APPS/benson.desktop" "$ICONS/benson.png"
  rm -f "${XDG_CONFIG_HOME:-$HOME/.config}/autostart/benson.desktop"
  echo "Benson removed. Settings in $DATA/Benson were kept; delete that folder to remove them too."
  exit 0
fi

if [ ! -x "$SRC/Benson" ]; then
  echo "Run this script from the unpacked Benson folder." >&2
  exit 1
fi

mkdir -p "$LIB" "$BIN" "$APPS" "$ICONS"
# ".update" holds what an automatic update left behind; it belongs to the copy being replaced.
rm -rf "$LIB"/* "$LIB/.update"
cp -R "$SRC"/. "$LIB"/
rm -f "$LIB/install.sh"
ln -sf "$LIB/Benson" "$BIN/benson"
cp "$LIB/Resources/benson.png" "$ICONS/benson.png"

cat > "$APPS/benson.desktop" <<DESKTOP
[Desktop Entry]
Type=Application
Name=Benson
GenericName=Desktop agent
Comment=Tell it what you want; it looks at your screen, then clicks and types to get it done
Exec="$LIB/Benson"
Icon=benson
Terminal=false
Categories=Utility;Accessibility;
Keywords=assistant;voice;agent;automation;
StartupNotify=false
DESKTOP

command -v update-desktop-database >/dev/null 2>&1 && update-desktop-database "$APPS" >/dev/null 2>&1 || true
echo "Installed. Start Benson from your app menu or run: benson"
case ":$PATH:" in
  *":$BIN:"*) ;;
  *) echo "Note: $BIN is not on your PATH; add it to use the benson command." ;;
esac
