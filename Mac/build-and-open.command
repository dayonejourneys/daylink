#!/bin/zsh
# Build DayLink.app from source and open it. Double-click this file.
cd "$(dirname "$0")"
# Prefer the full Xcode toolchain when present: the Command Line Tools alone
# are missing the SwiftUIMacros plugin this app needs.
if [ -d /Applications/Xcode.app ]; then
  export DEVELOPER_DIR=/Applications/Xcode.app/Contents/Developer
fi
echo "Building DayLink..."
swift build -c release --arch arm64 || { echo; echo "Build failed. Leave this window open and tell Theresa what it says."; read; exit 1; }
rm -rf DayLink.app GogglesLink.app
mkdir -p DayLink.app/Contents/MacOS DayLink.app/Contents/Resources
cp .build/arm64-apple-macosx/release/DayLink DayLink.app/Contents/MacOS/DayLink 2>/dev/null || cp .build/release/DayLink DayLink.app/Contents/MacOS/DayLink
cp Info.plist DayLink.app/Contents/Info.plist
for logo in DayOneJourneysLogo.png DayOneJourneysLogo.jpg DayOneJourneysLogo.jpeg; do
  [ -f "$logo" ] && cp "$logo" DayLink.app/Contents/Resources/ && echo "DayOneJourneys logo added to the interface."
done
if [ -d AppIcon.iconset ] && command -v iconutil >/dev/null; then
  iconutil -c icns AppIcon.iconset -o DayLink.app/Contents/Resources/AppIcon.icns && echo "App icon added: DayOneJourneys logo."
fi
# Bundle DayLink StreamCore into the app so a customer install needs no
# Homebrew, no Terminal and no downloads. Since 1.1 (DL-001) the engine
# comes from the pinned, hash-verified payload in StreamCore/payload —
# staged by StreamCore/fetch-streamcore.sh against
# StreamCore/STREAMCORE-MANIFEST.json — never from an undocumented
# developer folder. A production build FAILS if the verified payload is
# unavailable. Developers who still need the old folder can set
# DAYLINK_DEV_ENGINE=1, which falls back loudly and marks the bundle.
ENGINE_DEST="DayLink.app/Contents/Resources/engine"
PAYLOAD="StreamCore/payload"
# A manifest newer than the staged payload means the pinned
# components changed (Dec 8, 2026): restage so the new pins are
# fetched and verified instead of bundling the old set.
if [ -f "$PAYLOAD/.verified" ] && [ "StreamCore/STREAMCORE-MANIFEST.json" -nt "$PAYLOAD/.verified" ]; then
  echo "StreamCore manifest changed since the payload was staged; restaging."
  rm -f "$PAYLOAD/.verified"
fi
if [ ! -f "$PAYLOAD/.verified" ]; then
  echo "StreamCore payload not staged; fetching and verifying pinned components..."
  (cd StreamCore && zsh fetch-streamcore.sh) || true
fi
mkdir -p "$ENGINE_DEST/bin" "$ENGINE_DEST/scripts"
BUNDLED_FROM=""
if [ -f "$PAYLOAD/.verified" ] && [ -f "$PAYLOAD/bin/toolya" ]; then
  for b in toolya sckcap sckenc sckwin ffmpeg; do cp "$PAYLOAD/bin/$b" "$ENGINE_DEST/bin/$b"; done
  cp -R "$PAYLOAD/python" "$ENGINE_DEST/python"
  cp "$PAYLOAD/scripts/eyepiece.py" "$ENGINE_DEST/scripts/eyepiece.py"
  cp "$PAYLOAD/scripts/virtual_bridge.py" "$ENGINE_DEST/scripts/virtual_bridge.py"
  cp -R "$PAYLOAD/scripts/sckenc" "$ENGINE_DEST/scripts/sckenc"
  cp -R "$PAYLOAD/scripts/sckwin" "$ENGINE_DEST/scripts/sckwin"
  cp -R "$PAYLOAD/dist" "$ENGINE_DEST/dist"
  cp "$PAYLOAD/MANIFEST.json" "$ENGINE_DEST/MANIFEST.json"
  BUNDLED_FROM="verified StreamCore payload (pinned, hash-checked)"
elif [ -n "${DAYLINK_DEV_ENGINE:-}" ] && [ -f "$HOME/vibe-apps/dji-goggles3-pc-display/bin/toolya" ]; then
  ENGINE_SRC="$HOME/vibe-apps/dji-goggles3-pc-display"
  echo "WARNING: DAYLINK_DEV_ENGINE is set — bundling the UNVERIFIED developer engine from $ENGINE_SRC."
  echo "This build is for development only and must not be distributed."
  for b in toolya sckcap sckenc; do
    [ -f "$ENGINE_SRC/bin/$b" ] && cp "$ENGINE_SRC/bin/$b" "$ENGINE_DEST/bin/$b"
  done
  cp "$ENGINE_SRC/scripts/eyepiece.py" "$ENGINE_DEST/scripts/eyepiece.py"
  [ -d "$ENGINE_SRC/scripts/sckenc" ] && cp -R "$ENGINE_SRC/scripts/sckenc" "$ENGINE_DEST/scripts/sckenc"
  [ -d "$ENGINE_SRC/scripts/sckwin" ] && cp -R "$ENGINE_SRC/scripts/sckwin" "$ENGINE_DEST/scripts/sckwin"
  [ -d "$ENGINE_SRC/dist" ] && cp -R "$ENGINE_SRC/dist" "$ENGINE_DEST/dist"
  BUNDLED_FROM="DEVELOPMENT ONLY — unverified developer folder"
else
  echo
  echo "BUILD FAILED: no verified StreamCore payload, and the developer fallback is off."
  echo "Run:  cd StreamCore && zsh fetch-streamcore.sh"
  echo "That downloads the pinned components and verifies their SHA-256 hashes."
  read; exit 1
fi
# DayLink's own splash clip — the logo the goggles show while the
# stream starts. eyepiece.py picks it up from the engine root.
[ -f "StreamCore/splash.h264" ] && cp "StreamCore/splash.h264" "$ENGINE_DEST/splash.h264"
# The switching and loading cards (Dec 8, 2026) — same deal: the
# sender picks them up from the engine root by name.
[ -f "StreamCore/splash-switching.h264" ] && cp "StreamCore/splash-switching.h264" "$ENGINE_DEST/splash-switching.h264"
[ -f "StreamCore/splash-loading.h264" ] && cp "StreamCore/splash-loading.h264" "$ENGINE_DEST/splash-loading.h264"
# eyepiece.py rebuilds bin/sckenc at runtime whenever its timestamp is
# older than scripts/sckenc/main.swift (UPD-03) — and a mid-connect
# compile both stalls the stream past its readiness deadline and
# produces a binary macOS has never granted Screen Recording. Stamp
# the bundled encoder newest so the shipped binary is the one that
# always runs.
touch "$ENGINE_DEST/bin/sckenc"
# adb: copied from the build machine's Android SDK platform-tools (its
# redistribution review is an open item — see StreamCore/STREAMCORE-MANIFEST.json).
# The exact version and hash that went into THIS bundle are recorded in
# engine/ADB-INFO.txt so a shipped build is always traceable.
ADB_SRC=""
for a in "$HOME/Library/Android/sdk/platform-tools/adb" /opt/homebrew/bin/adb /usr/local/bin/adb; do
  if [ -x "$a" ]; then ADB_SRC="$a"; break; fi
done
if [ -n "$ADB_SRC" ]; then
  cp "$ADB_SRC" "$ENGINE_DEST/bin/adb"
  { echo "source: $ADB_SRC"; "$ADB_SRC" version | head -1; echo "sha256: $(shasum -a 256 "$ADB_SRC" | awk '{print $1}')"; } > "$ENGINE_DEST/ADB-INFO.txt"
else
  echo
  echo "BUILD FAILED: adb not found on this Mac (looked in the Android SDK platform-tools and Homebrew)."
  read; exit 1
fi
chmod +x "$ENGINE_DEST/bin/"* 2>/dev/null
echo "bundled-from: $BUNDLED_FROM" >> "$ENGINE_DEST/ADB-INFO.txt"
echo "Engine bundled into DayLink.app from $BUNDLED_FROM."
# Ship the license notices inside the app, not just on the website.
for doc in THIRD-PARTY-NOTICES.txt SOURCE-AVAILABILITY.md; do
  [ -f "$doc" ] && cp "$doc" "DayLink.app/Contents/Resources/$doc"
done
# Optional signing + notarization (DayLink 1.1): the Signing helper
# no-ops with a clear message when no Developer ID identity is in the
# Keychain or the API key is not staged, so unsigned developer builds
# keep working exactly as before.
if [ -f Signing/sign-and-notarize.sh ]; then
  zsh Signing/sign-and-notarize.sh DayLink.app || { echo; echo "Signing failed. Leave this window open and tell Theresa what it says."; read; exit 1; }
fi
rm -rf "$HOME/Desktop/DayLink.app" "$HOME/Desktop/GogglesLink.app"
cp -R DayLink.app "$HOME/Desktop/DayLink.app"
# The copy re-times every file; restamp the Desktop copy's encoder so
# no timestamp comparison anywhere can think it is stale (UPD-03).
touch "$HOME/Desktop/DayLink.app/Contents/Resources/engine/bin/sckenc" 2>/dev/null || true
echo "Built DayLink.app (Apple Silicon, runs on any M-series Mac). A copy is on your Desktop - opening it now."
# One runnable copy only: the Desktop one. The project-folder
# original is removed once the Desktop copy exists, so macOS never
# grows a second Screen Recording entry for it — two entries, one
# per copy, made every grant a guessing game (field, Dec 3, 2026).
rm -rf DayLink.app
open "$HOME/Desktop/DayLink.app"
