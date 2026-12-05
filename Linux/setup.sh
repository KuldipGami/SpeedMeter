#!/usr/bin/env bash
# SpeedMeter for Linux - per-user installer for the GNOME Shell extension.
#   bash SpeedMeterSetup.sh              -> installs for this user and turns it on
#   bash SpeedMeterSetup.sh --uninstall  -> removes it (and its settings / usage data)
# build.sh appends the extension to the end of this file to make dist/SpeedMeterSetup.sh;
# run from the source folder instead, it installs the extension folder next to it.
set -euo pipefail

NAME=SpeedMeter
VERSION=2.0.0
UUID=speedmeter@kuldip
EXT_DIR="${XDG_DATA_HOME:-$HOME/.local/share}/gnome-shell/extensions/$UUID"
DATA_DIR="${XDG_CONFIG_HOME:-$HOME/.config}/$NAME"

die() { echo "Error: $*" >&2; exit 1; }

# Adds/removes the extension in GNOME's enabled list (gjs ships with GNOME Shell).
set_enabled() {
    gjs -c '
        const {Gio} = imports.gi;
        const [uuid, on] = ARGV;
        const s = new Gio.Settings({schema_id: "org.gnome.shell"});
        const enabled = s.get_strv("enabled-extensions").filter(u => u !== uuid);
        if (on === "1")
            enabled.push(uuid);
        s.set_strv("enabled-extensions", enabled);
        s.set_strv("disabled-extensions", s.get_strv("disabled-extensions").filter(u => u !== uuid));
        Gio.Settings.sync();
    ' "$UUID" "$1"
}

extract_payload() {
    local line
    line=$(awk '/^__PAYLOAD_BELOW__$/ { print NR + 1; exit }' "$0")
    if [ -n "$line" ] && [ -n "$(tail -n +"$line" "$0" | head -c 1)" ]; then
        tail -n +"$line" "$0" | base64 -d | tar -xz -C "$1"
    elif [ -d "$(dirname "$0")/$UUID" ]; then
        cp -r "$(dirname "$0")/$UUID" "$1/"
    else
        die "the extension files are missing - run build.sh first"
    fi
}

install() {
    command -v gnome-shell >/dev/null || die "$NAME needs the GNOME desktop (GNOME Shell was not found)."
    local shell_major
    shell_major=$(gnome-shell --version | grep -oE '[0-9]+' | head -1)
    if [ "${shell_major:-0}" -lt 46 ]; then
        echo "Warning: GNOME Shell $shell_major is older than 46; $NAME may not load." >&2
    fi
    case "${XDG_CURRENT_DESKTOP:-}" in
        *GNOME*) ;;
        *) echo "Note: you're not in a GNOME session right now; $NAME only shows up in GNOME." >&2 ;;
    esac

    echo "Installing $NAME $VERSION to $EXT_DIR"
    tmp=$(mktemp -d)
    trap 'rm -rf "$tmp"' EXIT
    extract_payload "$tmp"
    rm -rf "$EXT_DIR"
    mkdir -p "$(dirname "$EXT_DIR")"
    mv "$tmp/$UUID" "$EXT_DIR"

    # Turn it on; GNOME keeps it on at every sign-in from now on.
    set_enabled 1
    if [ "$(gsettings get org.gnome.shell disable-user-extensions 2>/dev/null)" = "true" ]; then
        echo "Note: all extensions are currently switched off in the Extensions app." \
             "Turn them on there to see $NAME." >&2
    fi

    echo
    echo "$NAME has been installed. No administrator rights were needed."
    echo
    echo "GNOME only loads new or updated extensions at sign-in, so log out and back in"
    echo "to start it. It then shows your live speed in the top bar; click it to see"
    echo "today's data usage and options. To remove it, use the Extensions app or run:"
    echo "  bash $(basename "$0") --uninstall"

    if [ -t 0 ] && [ "${XDG_SESSION_TYPE:-}" != "x11" ] && command -v gnome-session-quit >/dev/null; then
        echo
        read -r -p "Log out now? Save your work first. [y/N] " answer
        case "$answer" in
            [yY]*) gnome-session-quit --logout ;;
        esac
    elif [ "${XDG_SESSION_TYPE:-}" = "x11" ]; then
        echo "(On X11 you can also press Alt+F2, type r and press Enter instead.)"
    fi
}

uninstall() {
    # Disabling first lets the running shell remove the widget and save one last time.
    set_enabled 0 || true
    sleep 1
    gnome-extensions uninstall "$UUID" >/dev/null 2>&1 || true
    rm -rf "$EXT_DIR" "$DATA_DIR"
    echo "$NAME has been removed."
}

[ "$(id -u)" -ne 0 ] || die "run this as your normal user, without sudo ($NAME is installed per user)."

case "${1:-}" in
    "") install ;;
    --uninstall|-u) uninstall ;;
    -h|--help) sed -n '2,6p' "$0" | sed 's/^# \{0,1\}//' ;;
    *) die "unknown option '$1' (try --help)" ;;
esac
exit 0

__PAYLOAD_BELOW__
