#!/usr/bin/env bash
# Publishes QuickPackage for one runtime identifier.
#
# Modes:
#   aot             Native AOT (primary release channel)
#   static          Native AOT with a static runtime and invariant globalization
#                   (experimental; not part of the default release matrix)
#   framework       Framework-dependent (needs the .NET 10 runtime)
#   self-contained  Self-contained .NET build (fallback channel)
set -euo pipefail

# shellcheck source=common.sh
source "$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)/common.sh"

MODE="aot"
RID="$(host_rid)"
VERSION=""
OUTPUT=""

usage() {
    cat >&2 <<'EOF'
usage: publish.sh [--mode aot|static|framework|self-contained]
                  [--rid linux-x64|linux-arm64]
                  [--version VERSION] --output DIR
EOF
    exit 2
}

while [ $# -gt 0 ]; do
    case "$1" in
        --mode) MODE="${2:?}"; shift 2 ;;
        --rid) RID="${2:?}"; shift 2 ;;
        --version) VERSION="${2:?}"; shift 2 ;;
        --output) OUTPUT="${2:?}"; shift 2 ;;
        -h|--help) usage ;;
        *) die "unknown argument: $1" ;;
    esac
done

[ -n "$OUTPUT" ] || usage
[ -n "$VERSION" ] || VERSION="$(default_version)"
[ -n "$VERSION" ] || die "version is empty"

case "$MODE" in
    aot|static)
        [ "$RID" = "$(host_rid)" ] || die \
            "Native AOT must run on a $RID host (current host: $(host_rid))."$'\n' \
            "Build arm64 AOT packages on the arm64 GitHub runner."
        ;;
    framework|self-contained) ;;
    *) die "unsupported build mode: $MODE" ;;
esac

PROPS=(
    "-p:Version=$VERSION"
    "-p:ContinuousIntegrationBuild=true"
)
DOTNET_ARGS=()
case "$MODE" in
    aot)
        PROPS+=("-p:PublishAot=true" "-p:StripSymbols=true")
        ;;
    static)
        # glibc static linking cannot dlopen ICU reliably, so the static
        # channel uses invariant globalization. Mesa/LLVM may still crash;
        # this channel is experimental and is not released by default.
        PROPS+=(
            "-p:PublishAot=true"
            "-p:StaticExecutable=true"
            "-p:PositionIndependentExecutable=false"
            "-p:InvariantGlobalization=true"
            "-p:LinkerFlavor=lld"
            "-p:StripSymbols=true"
        )
        warn "static AOT is experimental: Mesa/LLVM can crash on some systems"
        ;;
    framework)
        DOTNET_ARGS+=("--self-contained" "false")
        ;;
    self-contained)
        DOTNET_ARGS+=("--self-contained" "true")
        ;;
esac

require_command dotnet
rm -rf "$OUTPUT"
mkdir -p "$OUTPUT"
OUTPUT="$(cd "$OUTPUT" && pwd)"
log "publishing $PRODUCT $VERSION ($MODE, $RID)"
dotnet publish "$ROOT/src/QuickPackage/QuickPackage.csproj" \
    -c Release -r "$RID" --nologo \
    "${DOTNET_ARGS[@]}" "${PROPS[@]}" \
    -o "$OUTPUT"

strip_debug_files "$OUTPUT"
[ -x "$OUTPUT/QuickPackage" ] || die "publish did not produce $OUTPUT/QuickPackage"
if [ "$MODE" = "aot" ] || [ "$MODE" = "self-contained" ]; then
    if [ "$RID" = "$(host_rid)" ]; then
        "$OUTPUT/QuickPackage" --aot-self-test >/dev/null 2>&1 ||
            die "AOT self-test failed for $OUTPUT/QuickPackage"
    else
        warn "skipping self-test: the $RID binary cannot run on $(host_rid)"
    fi
fi
log "published to $OUTPUT"
