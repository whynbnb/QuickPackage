#!/usr/bin/env bash
# Builds one release channel and packages it.
#
# Examples:
#   ./packaging/build.sh
#   ./packaging/build.sh --mode aot --formats tar,deb,arch,appimage
#   ./packaging/build.sh --mode framework --formats tar
#   ./packaging/build.sh --mode self-contained --rid linux-arm64 --formats tar
set -euo pipefail

# shellcheck source=common.sh
source "$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)/common.sh"

MODE="aot"
RID="$(host_rid)"
VERSION=""
FORMATS=""
OUTPUT="$ROOT/dist/release"

usage() {
    cat >&2 <<'EOF'
usage: build.sh [--mode aot|static|framework|self-contained]
                [--rid linux-x64|linux-arm64]
                [--version VERSION]
                [--formats tar,deb,arch,appimage]
                [--output DIR]
EOF
    exit 2
}

while [ $# -gt 0 ]; do
    case "$1" in
        --mode) MODE="${2:?}"; shift 2 ;;
        --rid) RID="${2:?}"; shift 2 ;;
        --version) VERSION="${2:?}"; shift 2 ;;
        --formats) FORMATS="${2:?}"; shift 2 ;;
        --output) OUTPUT="${2:?}"; shift 2 ;;
        -h|--help) usage ;;
        *) die "unknown argument: $1" ;;
    esac
done

[ -n "$VERSION" ] || VERSION="$(default_version)"

case "$MODE" in
    aot) DEFAULT_FORMATS="tar,deb,arch,appimage" ;;
    self-contained) DEFAULT_FORMATS="tar" ;;
    framework) DEFAULT_FORMATS="tar" ;;
    static) DEFAULT_FORMATS="tar" ;;
    *) die "unsupported build mode: $MODE" ;;
esac
if [ -z "$FORMATS" ]; then
    FORMATS="$DEFAULT_FORMATS"
    if ! is_debian_like && [ "${ALLOW_NATIVE_DEB:-0}" != "1" ]; then
        case ",$FORMATS," in
            *,deb,*)
                FORMATS="$(printf '%s' "$FORMATS" | sed 's/,deb,/,/; s/^deb,//; s/,deb$//; s/^deb$//')"
                warn "skipping deb on $(host_pretty_name); set ALLOW_NATIVE_DEB=1 for a local test package"
                ;;
        esac
    fi
fi
[ -n "$FORMATS" ] || die "no package formats selected"

check_packaging_tools
mkdir -p "$OUTPUT"
OUTPUT="$(cd "$OUTPUT" && pwd)"
PUBLISH="$ROOT/dist/$VERSION/$RID/$MODE"

log "release $PRODUCT $VERSION ($MODE, $RID)"
"$ROOT/packaging/publish.sh" --mode "$MODE" --rid "$RID" \
    --version "$VERSION" --output "$PUBLISH"

IFS=',' read -r -a FORMAT_LIST <<< "$FORMATS"
for format in "${FORMAT_LIST[@]}"; do
    case "$format" in
        tar)
            "$ROOT/packaging/tar.sh" --input "$PUBLISH" --version "$VERSION" \
                --rid "$RID" --mode "$MODE" --output "$OUTPUT"
            ;;
        deb)
            if [ "$MODE" = "aot" ]; then
                "$ROOT/packaging/deb.sh" --input "$PUBLISH" --version "$VERSION" \
                    --rid "$RID" --mode "$MODE" --output "$OUTPUT"
            else
                warn "deb packages are built from the aot channel only; skipping"
            fi
            ;;
        arch)
            if [ "$MODE" = "aot" ]; then
                "$ROOT/packaging/arch.sh" --input "$PUBLISH" --version "$VERSION" \
                    --rid "$RID" --mode "$MODE" --output "$OUTPUT"
            else
                warn "Arch packages are built from the aot channel only; skipping"
            fi
            ;;
        appimage)
            if [ "$MODE" = "aot" ]; then
                "$ROOT/packaging/appimage.sh" --input "$PUBLISH" --version "$VERSION" \
                    --rid "$RID" --mode "$MODE" --output "$OUTPUT"
            else
                warn "AppImages are built from the aot channel only; skipping"
            fi
            ;;
        *) die "unknown format: $format" ;;
    esac
done

log "artifacts in $OUTPUT"
find "$OUTPUT" -maxdepth 1 -type f -printf '  %f\n' | sort
