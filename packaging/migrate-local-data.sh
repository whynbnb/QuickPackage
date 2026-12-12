#!/usr/bin/env bash
# One-time migration of the local user data from the pre-1.0 application id
# (org.quickpackage.QuickPackage) to me.whynbnb.QuickPackage.
#
# The application itself intentionally has no migration code. This helper only
# moves the current user's files and rewrites the absolute paths stored in the
# AppImage manifest and generated desktop entries.
set -euo pipefail

OLD_ID="org.quickpackage.QuickPackage"
NEW_ID="me.whynbnb.QuickPackage"
CONFIG_HOME="${XDG_CONFIG_HOME:-$HOME/.config}"
DATA_HOME="${XDG_DATA_HOME:-$HOME/.local/share}"
OLD_DATA="$DATA_HOME/quickpackage"
NEW_DATA="$DATA_HOME/$NEW_ID"
NEW_CONFIG="$CONFIG_HOME/$NEW_ID"
APPLICATIONS="$DATA_HOME/applications"
ICONS="$DATA_HOME/icons/hicolor"
METAINFO="$DATA_HOME/metainfo"

log() { printf '%s\n' "$*"; }

move_file() {
    local old="$1" new="$2"
    if [ ! -e "$old" ]; then
        return
    fi
    if [ -e "$new" ]; then
        log "keep existing $new (left $old in place)"
        return
    fi
    mv "$old" "$new"
    log "moved $old -> $new"
}

escape_sed() {
    printf '%s' "$1" | sed 's/[.[\*^$()+?{|]/\\&/g'
}

old_pattern="$(escape_sed "$OLD_DATA")"
new_replacement="$(printf '%s' "$NEW_DATA" | sed 's/[&|]/\\&/g')"

# Configuration and snapshots used to live directly in the XDG config root.
mkdir -p "$NEW_CONFIG"
move_file "$CONFIG_HOME/quickpackagerc" "$NEW_CONFIG/quickpackagerc"
move_file "$CONFIG_HOME/quickpackage-snapshots.json" \
    "$NEW_CONFIG/quickpackage-snapshots.json"
move_file "$CONFIG_HOME/quickpackage-snapshot-prefs.json" \
    "$NEW_CONFIG/quickpackage-snapshot-prefs.json"

# AppImages, their manifest, the software catalogue and snapshot icons.
if [ -d "$OLD_DATA" ]; then
    if [ -e "$NEW_DATA" ]; then
        log "keep existing $NEW_DATA (left $OLD_DATA in place)"
    else
        mv "$OLD_DATA" "$NEW_DATA"
        log "moved $OLD_DATA -> $NEW_DATA"
    fi
fi

# The AppImage manifest stores absolute paths, and so do the generated menu
# entries. Rewrite both after the directory move.
if [ -f "$NEW_DATA/appimages/index.json" ]; then
    sed -i "s|$old_pattern|$new_replacement|g" "$NEW_DATA/appimages/index.json"
    log "rewrote AppImage manifest paths"
fi

if [ -d "$APPLICATIONS" ]; then
    find "$APPLICATIONS" -maxdepth 1 -type f -name '*.desktop' -print0 |
        while IFS= read -r -d '' file; do
            if grep -q -- "$OLD_DATA" "$file" 2>/dev/null; then
                sed -i "s|$old_pattern|$new_replacement|g" "$file"
                log "rewrote $file"
            fi
        done
fi

# Rename the application's own desktop entry and icons.
move_file "$APPLICATIONS/$OLD_ID.desktop" "$APPLICATIONS/$NEW_ID.desktop"
if [ -f "$APPLICATIONS/$NEW_ID.desktop" ]; then
    sed -i "s|^Icon=.*|Icon=$NEW_ID|" "$APPLICATIONS/$NEW_ID.desktop"
fi

for old_icon in "$ICONS"/*/apps/"$OLD_ID".png; do
    [ -e "$old_icon" ] || continue
    new_icon="${old_icon%/"$OLD_ID".png}/$NEW_ID.png"
    if [ -e "$new_icon" ]; then
        rm -f "$old_icon"
    else
        mv "$old_icon" "$new_icon"
    fi
    log "renamed $old_icon"
done

move_file "$METAINFO/$OLD_ID.metainfo.xml" "$METAINFO/$NEW_ID.metainfo.xml"
move_file "$METAINFO/$OLD_ID.appdata.xml" "$METAINFO/$NEW_ID.appdata.xml"

if command -v update-desktop-database >/dev/null 2>&1; then
    update-desktop-database "$APPLICATIONS" >/dev/null 2>&1 || true
fi
if command -v gtk-update-icon-cache >/dev/null 2>&1; then
    gtk-update-icon-cache -f -t "$ICONS" >/dev/null 2>&1 || true
fi

log "local data migration finished"
