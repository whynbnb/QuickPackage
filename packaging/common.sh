#!/usr/bin/env bash
# Shared helpers for the release packaging scripts.
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
MAINTAINER="${MAINTAINER:-QuickPackage contributors <quickpackage@users.noreply.github.com>}"
HOMEPAGE="https://github.com/whynbnb/QuickPackage"
LICENSE_ID="GPL-3.0-or-later"
PRODUCT="QuickPackage"
PACKAGE="quickpackage"

log() { printf '%s\n' "$*" >&2; }
warn() { printf 'warning: %s\n' "$*" >&2; }
die() { printf 'error: %s\n' "$*" >&2; exit 1; }

require_command() {
    command -v "$1" >/dev/null 2>&1 || die "required command not found: $1"
}

default_version() {
    local version
    version="$(sed -n 's:.*<Version>\([^<]*\)</Version>.*:\1:p' \
        "$ROOT/src/QuickPackage/QuickPackage.csproj" | head -1)"
    [ -n "$version" ] || die "could not read <Version> from QuickPackage.csproj"
    printf '%s\n' "$version"
}

host_rid() {
    case "$(uname -m)" in
        x86_64) printf 'linux-x64\n' ;;
        aarch64|arm64) printf 'linux-arm64\n' ;;
        *) die "unsupported host architecture: $(uname -m)" ;;
    esac
}

rid_to_deb_arch() {
    case "$1" in
        linux-x64) printf 'amd64\n' ;;
        linux-arm64) printf 'arm64\n' ;;
        *) die "unsupported runtime identifier: $1" ;;
    esac
}

rid_to_arch() {
    case "$1" in
        linux-x64) printf 'x86_64\n' ;;
        linux-arm64) printf 'aarch64\n' ;;
        *) die "unsupported runtime identifier: $1" ;;
    esac
}

rid_to_appimage_arch() {
    case "$1" in
        linux-x64) printf 'x86_64\n' ;;
        linux-arm64) printf 'aarch64\n' ;;
        *) die "unsupported runtime identifier: $1" ;;
    esac
}

mode_suffix() {
    case "$1" in
        aot) printf '\n' ;;
        framework) printf -- '-framework\n' ;;
        self-contained) printf -- '-self-contained\n' ;;
        static) printf -- '-static\n' ;;
        *) die "unsupported build mode: $1" ;;
    esac
}

is_debian_like() {
    grep -qiE '^(ID|ID_LIKE)=.*(debian|ubuntu)' /etc/os-release 2>/dev/null
}

host_pretty_name() {
    if [ -r /etc/os-release ]; then
        # shellcheck disable=SC1091
        (. /etc/os-release; printf '%s' "${PRETTY_NAME:-this host}")
    else
        printf 'this host\n'
    fi
}

copy_tree() {
    local source="$1" target="$2"
    mkdir -p "$target"
    (cd "$source" && tar -cf - .) | (cd "$target" && tar -xf -)
}

strip_debug_files() {
    find "$1" -type f \( -name '*.dbg' -o -name '*.pdb' \) -delete
}

# Verify the common tools used by every packager.
check_packaging_tools() {
    require_command tar
    require_command zstd
    require_command sha256sum
}
