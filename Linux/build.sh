#!/usr/bin/env bash
# Builds SpeedMeter for Linux (a GNOME Shell extension).
#   dist/SpeedMeterSetup.sh                      - the installer to copy to other PCs
#   dist/speedmeter@kuldip.shell-extension.zip   - the plain extension bundle
#                                                  (gnome-extensions install / extensions.gnome.org)
set -euo pipefail
cd "$(dirname "$0")"

UUID=speedmeter@kuldip
mkdir -p dist

if command -v gnome-extensions >/dev/null; then
    gnome-extensions pack "$UUID" --extra-source=meter.js --extra-source=widgets.js --extra-source=menu.js --extra-source=overlay.js --out-dir=dist --force
else
    # No GNOME here (e.g. a CI runner): the bundle is a plain zip of the same files.
    rm -f "dist/$UUID.shell-extension.zip"
    (cd "$UUID" && zip -q "../dist/$UUID.shell-extension.zip" metadata.json extension.js meter.js widgets.js menu.js overlay.js stylesheet.css)
fi

# The installer is setup.sh with the extension appended (base64 tar.gz).
{
    cat setup.sh
    tar -czf - --owner=0 --group=0 \
        "$UUID/metadata.json" "$UUID/extension.js" "$UUID/meter.js" "$UUID/widgets.js" "$UUID/menu.js" "$UUID/overlay.js" "$UUID/stylesheet.css" | base64
} > dist/SpeedMeterSetup.sh
chmod +x dist/SpeedMeterSetup.sh

echo "Built dist/SpeedMeterSetup.sh and dist/$UUID.shell-extension.zip"
