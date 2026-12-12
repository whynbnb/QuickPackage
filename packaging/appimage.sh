#!/usr/bin/env bash
# Builds a single-file AppImage around an AOT (or self-contained) publish.
# appimagetool is downloaded on demand and cached in dist/tools.
set -euo pipefail

# shellcheck source=common.sh
source "$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)/common.sh"

INPUT=""
VERSION=""
RID="$(host_rid)"
MODE="aot"
OUTPUT="$ROOT/dist/release"

while [ $# -gt 0 ]; do
    case "$1" in
        --input) INPUT="${2:?}"; shift 2 ;;
        --version) VERSION="${2:?}"; shift 2 ;;
        --rid) RID="${2:?}"; shift 2 ;;
        --mode) MODE="${2:?}"; shift 2 ;;
        --output) OUTPUT="${2:?}"; shift 2 ;;
        *) die "unknown argument: $1" ;;
    esac
done

[ -n "$INPUT" ] || die "--input is required"
[ -n "$VERSION" ] || VERSION="$(default_version)"
[ -x "$INPUT/QuickPackage" ] || die "$INPUT does not contain QuickPackage"
INPUT="$(cd "$INPUT" && pwd)"
case "$MODE" in aot) ;; *) die "AppImages are built from the AOT channel only" ;; esac

APPIMAGE_ARCH="$(rid_to_appimage_arch "$RID")"
STAGE="$ROOT/dist/stage/appimage-$APPIMAGE_ARCH-$MODE"
APPDIR="$STAGE/QuickPackage.AppDir"
rm -rf "$STAGE"
mkdir -p "$APPDIR/usr/share/icons/hicolor" "$APPDIR/usr/share/metainfo" \
    "$APPDIR/usr/share/applications"

copy_tree "$INPUT" "$APPDIR"
strip_debug_files "$APPDIR"
chmod -R a+rX "$APPDIR"

sed "s|^Exec=.*|Exec=QuickPackage|" \
    "$ROOT/data/org.quickpackage.QuickPackage.desktop" \
    > "$APPDIR/org.quickpackage.QuickPackage.desktop"
cp "$APPDIR/org.quickpackage.QuickPackage.desktop" \
    "$APPDIR/usr/share/applications/org.quickpackage.QuickPackage.desktop"
cp "$ROOT/data/icons/hicolor/256x256/apps/org.quickpackage.QuickPackage.png" \
    "$APPDIR/org.quickpackage.QuickPackage.png"
cp -a "$ROOT/data/icons/hicolor/." "$APPDIR/usr/share/icons/hicolor/"
cp "$ROOT/data/org.quickpackage.QuickPackage.metainfo.xml" \
    "$APPDIR/usr/share/metainfo/"
# appimagetool historically looks for the .appdata.xml spelling.
cp "$ROOT/data/org.quickpackage.QuickPackage.metainfo.xml" \
    "$APPDIR/usr/share/metainfo/org.quickpackage.QuickPackage.appdata.xml"
cp "$ROOT/LICENSE" "$APPDIR/LICENSE"
install -m 755 "$ROOT/packaging/appimage/AppRun" "$APPDIR/AppRun"

TOOLS="$ROOT/dist/tools"
TOOL="$TOOLS/appimagetool-$APPIMAGE_ARCH.AppImage"
RUNTIME="$TOOLS/runtime-$APPIMAGE_ARCH"
mkdir -p "$TOOLS"
if [ ! -x "$TOOL" ]; then
    require_command curl
    URL="https://github.com/AppImage/appimagetool/releases/download/continuous/appimagetool-$APPIMAGE_ARCH.AppImage"
    log "downloading $URL"
    curl -fL --retry 3 --connect-timeout 20 -o "$TOOL" "$URL"
    chmod +x "$TOOL"
fi
if [ ! -s "$RUNTIME" ]; then
    require_command curl
    URL="https://github.com/AppImage/type2-runtime/releases/download/continuous/runtime-$APPIMAGE_ARCH"
    log "downloading $URL"
    curl -fL --retry 3 --connect-timeout 20 -o "$RUNTIME" "$URL"
fi

mkdir -p "$OUTPUT"
OUTPUT="$(cd "$OUTPUT" && pwd)"
APPIMAGE="$OUTPUT/$PRODUCT-$VERSION-linux-$APPIMAGE_ARCH.AppImage"
rm -f "$APPIMAGE"
ARCH="$APPIMAGE_ARCH" "$TOOL" --appimage-extract-and-run \
    --runtime-file "$RUNTIME" "$APPDIR" "$APPIMAGE"
chmod +x "$APPIMAGE"

if [ "${SKIP_APPIMAGE_SMOKE:-0}" != "1" ]; then
    "$APPIMAGE" --appimage-extract-and-run --aot-self-test
fi
log "created $APPIMAGE"
