#!/usr/bin/env bash
# Builds a Debian binary package without requiring dpkg-deb. Works on any
# Linux host with ar, tar and xz, so the same script runs on Arch locally and
# on the Ubuntu CI runner.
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
case "$MODE" in aot) ;; *) die "deb packages are built from the AOT channel only" ;; esac

# A binary built on a newer glibc may require symbols that older Debian
# systems do not have. CI builds on Ubuntu 22.04 (glibc 2.35); a local Arch
# build is useful for testing but not safe to publish.
if ! grep -qiE '^(ID|ID_LIKE)=.*(debian|ubuntu)' /etc/os-release 2>/dev/null; then
    warn "building a .deb on $(host_pretty_name)"
    warn "the binary links the host glibc; use the Ubuntu 22.04 CI runner for release debs"
    [ "${ALLOW_NATIVE_DEB:-0}" = "1" ] || die \
        "refusing to publish a host-linked deb; set ALLOW_NATIVE_DEB=1 to build a local test package"
fi

DEB_ARCH="$(rid_to_deb_arch "$RID")"
if command -v xz >/dev/null 2>&1; then
    DEB_COMPRESS_EXT="xz"
    DEB_TAR_FLAG="J"
else
    require_command gzip
    DEB_COMPRESS_EXT="gz"
    DEB_TAR_FLAG="z"
fi
STAGE="$ROOT/dist/stage/deb-$DEB_ARCH-$MODE"
ROOTDIR="$STAGE/root"
CONTROL="$STAGE/DEBIAN"
rm -rf "$STAGE"
mkdir -p "$ROOTDIR/usr/lib/quickpackage" "$ROOTDIR/usr/bin" \
    "$ROOTDIR/usr/share/applications" "$ROOTDIR/usr/share/icons/hicolor" \
    "$ROOTDIR/usr/share/metainfo" "$ROOTDIR/usr/share/doc/$PACKAGE" "$CONTROL"

copy_tree "$INPUT" "$ROOTDIR/usr/lib/quickpackage"
strip_debug_files "$ROOTDIR/usr/lib/quickpackage"
ln -s ../lib/quickpackage/QuickPackage "$ROOTDIR/usr/bin/$PACKAGE"

sed "s|^Exec=.*|Exec=$PACKAGE|" \
    "$ROOT/data/org.quickpackage.QuickPackage.desktop" \
    > "$ROOTDIR/usr/share/applications/org.quickpackage.QuickPackage.desktop"
cp -a "$ROOT/data/icons/hicolor/." "$ROOTDIR/usr/share/icons/hicolor/"
cp "$ROOT/data/org.quickpackage.QuickPackage.metainfo.xml" \
    "$ROOTDIR/usr/share/metainfo/"

cp "$ROOT/LICENSE" "$ROOTDIR/usr/share/doc/$PACKAGE/LICENSE"
cp "$ROOT/README.md" "$ROOTDIR/usr/share/doc/$PACKAGE/README.md"
cp "$ROOT/README.zh-CN.md" "$ROOTDIR/usr/share/doc/$PACKAGE/README.zh-CN.md"
cat > "$ROOTDIR/usr/share/doc/$PACKAGE/copyright" <<EOF
Format: https://www.debian.org/doc/packaging-manuals/copyright-format/1.0/
Upstream-Name: $PRODUCT
Source: $HOMEPAGE

Files: *
Copyright: $PRODUCT contributors
License: $LICENSE_ID
 On Debian systems the complete text of the GNU General Public License
 version 3 can be found in /usr/share/common-licenses/GPL-3.
EOF

install -m 755 "$ROOT/packaging/deb/postinst" "$CONTROL/postinst"
install -m 755 "$ROOT/packaging/deb/postrm" "$CONTROL/postrm"

# md5sums omit symlinks, which dpkg verifies separately.
(cd "$ROOTDIR" && find . -type f -printf '%P\0' | sort -z | xargs -0 md5sum) \
    > "$CONTROL/md5sums"

INSTALLED_SIZE="$(du -sk "$ROOTDIR" | cut -f1)"
DEPENDS="libc6 (>= 2.35), libstdc++6, libgcc-s1, libfontconfig1, libfreetype6, libexpat1, zlib1g, libbz2-1.0, libpng16-16, libbrotli1, libx11-6, libxext6, libxfixes3, libxi6, libxrandr2, libxcursor1, libwayland-client0, libwayland-cursor0, libwayland-egl1, libxkbcommon0, libegl1, libgl1, libicu70 | libicu72 | libicu74 | libicu76 | libicu78, libssl3 | libssl3t64"
cat > "$CONTROL/control" <<EOF
Package: $PACKAGE
Version: $VERSION
Architecture: $DEB_ARCH
Maintainer: $MAINTAINER
Installed-Size: $INSTALLED_SIZE
Depends: $DEPENDS
Recommends: flatpak, cargo
Suggests: paru | yay, pacman-contrib, mise, rustup, fvm
Section: admin
Priority: optional
Homepage: $HOMEPAGE
Description: Unified package manager for Linux
 QuickPackage manages system packages, Flatpak, cargo, mise, rustup, fvm and
 AppImages from one Avalonia window. It uses the package manager that owns the
 machine (pacman/AUR on Arch, APT/dpkg on Debian) and keeps isolated backends in
 separate scopes.
EOF

chmod 644 "$CONTROL/control" "$CONTROL/md5sums"
chmod 755 "$CONTROL/postinst" "$CONTROL/postrm"
find "$ROOTDIR" -type d -exec chmod 755 {} +
find "$ROOTDIR" -type f -exec chmod 644 {} +
chmod 755 "$ROOTDIR/usr/lib/quickpackage/QuickPackage"
find "$ROOTDIR/usr/lib/quickpackage" -maxdepth 1 -name '*.so*' -exec chmod 755 {} +

printf '2.0\n' > "$STAGE/debian-binary"

mkdir -p "$OUTPUT"
OUTPUT="$(cd "$OUTPUT" && pwd)"
DEB="$OUTPUT/${PACKAGE}_${VERSION}_${DEB_ARCH}.deb"
rm -f "$DEB"
if command -v ar >/dev/null 2>&1; then
    ( cd "$CONTROL" && tar --owner=0 --group=0 --numeric-owner -c"$DEB_TAR_FLAG"f \
        "$STAGE/control.tar.$DEB_COMPRESS_EXT" . )
    ( cd "$ROOTDIR" && tar --owner=0 --group=0 --numeric-owner -c"$DEB_TAR_FLAG"f \
        "$STAGE/data.tar.$DEB_COMPRESS_EXT" . )
    ( cd "$STAGE" && ar rcs "$DEB" debian-binary \
        "control.tar.$DEB_COMPRESS_EXT" "data.tar.$DEB_COMPRESS_EXT" )
elif command -v dpkg-deb >/dev/null 2>&1; then
    # Minimal Debian images may not ship binutils. dpkg-deb understands the
    # same staged tree when DEBIAN lives next to the payload.
    BUILDROOT="$STAGE/dpkg-root"
    rm -rf "$BUILDROOT"
    mkdir -p "$BUILDROOT"
    cp -a "$ROOTDIR/." "$BUILDROOT/"
    cp -a "$CONTROL" "$BUILDROOT/DEBIAN"
    dpkg-deb --root-owner-group --build "$BUILDROOT" "$DEB" >/dev/null
else
    die "install binutils (ar) or dpkg-deb to build the .deb"
fi

if command -v dpkg-deb >/dev/null 2>&1; then
    dpkg-deb --info "$DEB" >/dev/null
    log "verified $DEB"
fi
log "created $DEB"
