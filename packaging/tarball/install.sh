#!/usr/bin/env bash
# Installs a QuickPackage tarball for the current user (or system-wide with
# --system). The tarball is relocatable: PREFIX or --prefix overrides the
# destination.
set -euo pipefail

PREFIX="${PREFIX:-$HOME/.local}"
SYSTEM=0
while [ $# -gt 0 ]; do
    case "$1" in
        --system) SYSTEM=1; shift ;;
        --prefix) PREFIX="${2:?}"; shift 2 ;;
        -h|--help)
            cat <<'EOF'
usage: ./install.sh [--system] [--prefix DIR]
  --system   install under /usr/local (run with sudo)
  --prefix   install under DIR instead of ~/.local
EOF
            exit 0
            ;;
        *) echo "unknown argument: $1" >&2; exit 2 ;;
    esac
done
[ "$SYSTEM" = "1" ] && PREFIX="/usr/local"

HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
BIN_DIR="$PREFIX/bin"
LIB_DIR="$PREFIX/lib/quickpackage"
APPLICATIONS="$PREFIX/share/applications"
ICONS="$PREFIX/share/icons/hicolor"
METAINFO="$PREFIX/share/metainfo"

install -d "$BIN_DIR" "$LIB_DIR" "$APPLICATIONS" "$ICONS" "$METAINFO"
cp -a "$HERE/." "$LIB_DIR/"
rm -f "$LIB_DIR/install.sh"
ln -sfn "$LIB_DIR/QuickPackage" "$BIN_DIR/QuickPackage"

sed "s|^Exec=.*|Exec=$BIN_DIR/QuickPackage|" \
    "$HERE/share/applications/org.quickpackage.QuickPackage.desktop" \
    > "$APPLICATIONS/org.quickpackage.QuickPackage.desktop"
cp -a "$HERE/share/icons/hicolor/." "$ICONS/"
cp "$HERE/share/metainfo/org.quickpackage.QuickPackage.metainfo.xml" "$METAINFO/"

update-desktop-database "$APPLICATIONS" >/dev/null 2>&1 || true
gtk-update-icon-cache -f -t "$ICONS" >/dev/null 2>&1 || true

echo "QuickPackage installed under $PREFIX"
echo "Launcher: $BIN_DIR/QuickPackage"
if [ "$SYSTEM" = "0" ]; then
    echo "Make sure $BIN_DIR is in PATH."
fi
