#!/usr/bin/env bash
# Creates a relocatable tarball with the desktop entry, icons, docs and an
# install helper.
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

ARCH="$(rid_to_arch "$RID")"
SUFFIX="$(mode_suffix "$MODE")"
NAME="$PRODUCT-$VERSION-linux-$ARCH$SUFFIX"
STAGE="$ROOT/dist/stage/$NAME"

rm -rf "$STAGE"
mkdir -p "$STAGE"
copy_tree "$INPUT" "$STAGE"
strip_debug_files "$STAGE"

mkdir -p "$STAGE/share/applications" "$STAGE/share/icons/hicolor" \
    "$STAGE/share/metainfo" "$STAGE/docs"
cp "$ROOT/data/org.quickpackage.QuickPackage.desktop" "$STAGE/share/applications/"
cp -a "$ROOT/data/icons/hicolor/." "$STAGE/share/icons/hicolor/"
cp "$ROOT/data/org.quickpackage.QuickPackage.metainfo.xml" "$STAGE/share/metainfo/"
cp "$ROOT/LICENSE" "$ROOT/README.md" "$ROOT/README.zh-CN.md" "$STAGE/"
cp -a "$ROOT/docs/en" "$ROOT/docs/zh-CN" "$STAGE/docs/"
install -m 755 "$ROOT/packaging/tarball/install.sh" "$STAGE/install.sh"

mkdir -p "$OUTPUT"
OUTPUT="$(cd "$OUTPUT" && pwd)"
tar -C "$(dirname "$STAGE")" -czf "$OUTPUT/$NAME.tar.gz" "$NAME"
log "created $OUTPUT/$NAME.tar.gz"
