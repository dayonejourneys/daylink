#!/bin/zsh
# DayLink StreamCore fetch + verify (DL-001).
#
# Downloads the three pinned release assets named in
# STREAMCORE-MANIFEST.json, verifies each SHA-256, stages them into
# ./payload, copies the vendored scripts from ./vendor, and builds
# bin/sckenc from the pinned source. Any mismatch or missing tool
# stops the script with a non-zero exit — a build must never proceed
# with an unverified or incomplete engine.
#
# Usage: zsh fetch-streamcore.sh [--force]
#   payload/ is rebuilt only when missing or --force is given.

set -euo pipefail
cd "$(dirname "$0")"

MANIFEST="STREAMCORE-MANIFEST.json"
PAYLOAD="payload"
FORCE="${1:-}"

if [[ -d "$PAYLOAD/bin" && -f "$PAYLOAD/.verified" && "$FORCE" != "--force" ]]; then
  echo "StreamCore payload already staged and verified (use --force to redo)."
  exit 0
fi

command -v curl >/dev/null || { echo "ERROR: curl not found."; exit 1; }
command -v shasum >/dev/null || { echo "ERROR: shasum not found."; exit 1; }
command -v swiftc >/dev/null || { echo "ERROR: swiftc not found (needed to build sckenc). Install Xcode or the Command Line Tools."; exit 1; }
[[ -f "$MANIFEST" ]] || { echo "ERROR: $MANIFEST missing."; exit 1; }

# Read the manifest with the system python3 (build machines have the
# Xcode toolchain, so this is the real interpreter, not the stub).
read -r URLBASE T_ASSET T_SHA S_ASSET S_SHA D_ASSET D_SHA < <(/usr/bin/python3 - "$MANIFEST" <<'PYEOF'
import json, sys
m = json.load(open(sys.argv[1]))
a = {x["name"]: x for x in m["assets"]}
print(m["release"]["urlBase"],
      "toolya-macos-arm64", a["toolya-macos-arm64"]["sha256"],
      "sckcap-macos-arm64", a["sckcap-macos-arm64"]["sha256"],
      "natartos-eyepiece-dist.tar.gz", a["natartos-eyepiece-dist.tar.gz"]["sha256"])
PYEOF
)

# The two self-containment assets (Dec 8, 2026) live at their own
# URLs, not under the release base: a static ffmpeg and a portable
# Python, so a customer Mac needs nothing installed.
read -r FF_ASSET FF_URL FF_SHA PY_ASSET PY_URL PY_SHA < <(/usr/bin/python3 - "$MANIFEST" <<'PYEOF'
import json, sys
m = json.load(open(sys.argv[1]))
a = {x["name"]: x for x in m["assets"]}
f, p = a["ffmpeg-macos-arm64"], a["python-macos-arm64"]
print("ffmpeg-macos-arm64.zip", f["url"], f["sha256"],
      "python-macos-arm64.tar.gz", p["url"], p["sha256"])
PYEOF
)

verify() { # file expected_sha label
  local actual
  actual="$(shasum -a 256 "$1" | awk '{print $1}')"
  if [[ "$actual" != "$2" ]]; then
    echo "ERROR: SHA-256 mismatch for $3"
    echo "  expected: $2"
    echo "  actual:   $actual"
    echo "Refusing to stage an unverified StreamCore component."
    exit 1
  fi
  echo "verified $3  $actual"
}

TMP="$(mktemp -d)"
trap 'rm -rf "$TMP"' EXIT

for asset in "$T_ASSET" "$S_ASSET" "$D_ASSET"; do
  echo "downloading $asset"
  curl -fL --retry 2 -o "$TMP/$asset" "$URLBASE/$asset"
done
echo "downloading ffmpeg (bundled encoder)"
curl -fL --retry 2 -o "$TMP/$FF_ASSET" "$FF_URL"
echo "downloading python (bundled runtime)"
curl -fL --retry 2 -o "$TMP/$PY_ASSET" "$PY_URL"
verify "$TMP/$T_ASSET" "$T_SHA" "toolya"
verify "$TMP/$S_ASSET" "$S_SHA" "sckcap"
verify "$TMP/$D_ASSET" "$D_SHA" "natartos eyepiece dist"
verify "$TMP/$FF_ASSET" "$FF_SHA" "ffmpeg"
verify "$TMP/$PY_ASSET" "$PY_SHA" "python"

# Verify the vendored scripts against the manifest before staging.
V_EYE="$(/usr/bin/python3 -c "import json;print([v['sha256'] for v in json.load(open('$MANIFEST'))['vendored'] if v['path']=='scripts/eyepiece.py'][0])")"
V_ENC="$(/usr/bin/python3 -c "import json;print([v['sha256'] for v in json.load(open('$MANIFEST'))['vendored'] if v['path']=='scripts/sckenc/main.swift'][0])")"
V_VB="$(/usr/bin/python3 -c "import json;print([v['sha256'] for v in json.load(open('$MANIFEST'))['vendored'] if v['path']=='scripts/virtual_bridge.py'][0])")"
V_WIN="$(/usr/bin/python3 -c "import json;print([v['sha256'] for v in json.load(open('$MANIFEST'))['vendored'] if v['path']=='scripts/sckwin/main.swift'][0])")"
verify "vendor/scripts/eyepiece.py" "$V_EYE" "vendored eyepiece.py"
verify "vendor/scripts/sckenc/main.swift" "$V_ENC" "vendored sckenc source"
verify "vendor/scripts/virtual_bridge.py" "$V_VB" "vendored virtual bridge"
verify "vendor/scripts/sckwin/main.swift" "$V_WIN" "vendored sckwin source"

rm -rf "$PAYLOAD"
mkdir -p "$PAYLOAD/bin" "$PAYLOAD/scripts/sckenc" "$PAYLOAD/scripts/sckwin" "$PAYLOAD/dist"
cp "$TMP/$T_ASSET" "$PAYLOAD/bin/toolya"
cp "$TMP/$S_ASSET" "$PAYLOAD/bin/sckcap"
tar -xzf "$TMP/$D_ASSET" -C "$PAYLOAD/dist"

# The bundled encoder: the archive holds one bare ffmpeg binary.
echo "staging bundled ffmpeg"
unzip -o -j "$TMP/$FF_ASSET" -d "$TMP/ffx" >/dev/null
cp "$TMP/ffx/ffmpeg" "$PAYLOAD/bin/ffmpeg"
chmod +x "$PAYLOAD/bin/ffmpeg"

# The bundled Python: a portable CPython tree, pruned to the
# interpreter plus the standard library the bundled scripts use.
# A customer Mac's /usr/bin/python3 is only a stub until the Xcode
# tools are installed, so the bridge runs on this one instead.
# Dropped: pip and the package machinery, Tcl/Tk, the idle, the
# static embedder library, headers, and caches -- nothing the
# bridge or the virtual bridge imports.
echo "staging bundled python (pruned)"
tar -xzf "$TMP/$PY_ASSET" -C "$PAYLOAD"
PYROOT="$PAYLOAD/python"
rm -rf "$PYROOT/include" "$PYROOT/share" "$PYROOT/lib/pkgconfig" \
       "$PYROOT/lib/tcl9" "$PYROOT/lib/tcl9.0" "$PYROOT/lib/tk9.0" \
       "$PYROOT/lib/itcl4.3.8" "$PYROOT/lib/thread3.0.6"
rm -f "$PYROOT/lib/libpython3.12.dylib" "$PYROOT/lib/libtcl9.0.dylib" "$PYROOT/lib/libtcl9tk9.0.dylib"
rm -f "$PYROOT/bin/2to3" "$PYROOT/bin/2to3-3.12" "$PYROOT/bin/idle3" "$PYROOT/bin/idle3.12" \
      "$PYROOT/bin/pip" "$PYROOT/bin/pip3" "$PYROOT/bin/pip3.12" \
      "$PYROOT/bin/pydoc3" "$PYROOT/bin/pydoc3.12" \
      "$PYROOT/bin/python3-config" "$PYROOT/bin/python3.12-config"
PYLIB="$PYROOT/lib/python3.12"
rm -rf "$PYLIB/site-packages" "$PYLIB/ensurepip" "$PYLIB/idlelib" "$PYLIB/tkinter" \
       "$PYLIB/lib2to3" "$PYLIB/pydoc_data" "$PYLIB/turtledemo" "$PYLIB/venv" \
       "$PYLIB/config-3.12-darwin" "$PYLIB/test"
rm -f "$PYLIB/turtle.py" "$PYLIB/lib-dynload/_tkinter.cpython-312-darwin.so"
find "$PYROOT" -name __pycache__ -type d -prune -exec rm -rf {} + 2>/dev/null || true
chmod +x "$PYROOT/bin/python3.12"
cp vendor/scripts/eyepiece.py "$PAYLOAD/scripts/eyepiece.py"
cp vendor/scripts/virtual_bridge.py "$PAYLOAD/scripts/virtual_bridge.py"
cp vendor/scripts/sckenc/main.swift "$PAYLOAD/scripts/sckenc/main.swift"
cp vendor/scripts/sckwin/main.swift "$PAYLOAD/scripts/sckwin/main.swift"
chmod +x "$PAYLOAD/bin/toolya" "$PAYLOAD/bin/sckcap"

echo "building bin/sckenc from pinned source"
# The helpers are pinned to the app's macOS floor (Dec 8, 2026
# portability audit): a bare swiftc stamps the BUILD host's OS as
# the minimum, which left these helpers refusing to launch on any
# Mac below the build machine's macOS 27.
swiftc -O -target arm64-apple-macosx14.0 -o "$PAYLOAD/bin/sckenc" "$PAYLOAD/scripts/sckenc/main.swift"
chmod +x "$PAYLOAD/bin/sckenc"

echo "building bin/sckwin from pinned source"
swiftc -O -target arm64-apple-macosx14.0 -o "$PAYLOAD/bin/sckwin" "$PAYLOAD/scripts/sckwin/main.swift"
chmod +x "$PAYLOAD/bin/sckwin"

cp "$MANIFEST" "$PAYLOAD/MANIFEST.json"
date -u "+%Y-%m-%dT%H:%M:%SZ" > "$PAYLOAD/.verified"
echo "StreamCore payload staged and verified in $PAYLOAD/"
