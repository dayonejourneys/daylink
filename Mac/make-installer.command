#!/bin/zsh
# Build the DayLink customer installer: DayLink-0.9-Mac.pkg
# Double-click this file. It wraps the finished DayLink.app from
# the Desktop into a signed, notarized installer package that
# installs the app into /Applications and leaves a shortcut on
# the customer's Desktop. The app itself is untouched -- this is
# packaging only. It lives in the project folder and can also be
# run from a copy anywhere (the Desktop, next to the rebuild
# launcher): it always works on the project folder below.
cd "$HOME/vibe-apps/GogglesLink-1.1"
set -u

# Log the whole run where Theresa can read it back (Terminal
# itself is not visible to her computer control).
LOG="$HOME/Library/Logs/DayLink/installer.log"
mkdir -p "$(dirname "$LOG")"
exec > >(tee -a "$LOG") 2>&1
echo "=== Make DayLink Installer run: $(date) ==="

APP="$HOME/Desktop/DayLink.app"
OUT="$HOME/Desktop/DayLink-0.9-Mac.pkg"
SIGN_DIR="Signing"

fail() { echo; echo "INSTALLER FAILED: $1"; echo "Leave this window open and tell Theresa what it says."; read; exit 1; }

[ -d "$APP" ] || fail "DayLink.app is not on the Desktop. Run the Rebuild DayLink launcher first."

# The installer identity is a separate certificate from the app
# identity (Developer ID Installer, not Application). Stop with
# clear instructions when it is missing, so nothing half-builds.
# NOTE: no -p codesigning filter here -- installer certificates
# carry a package-signing usage, not the code-signing one, so the
# codesigning policy would never list them.
IDENTITY=$(security find-identity -v 2>/dev/null | grep "Developer ID Installer" | head -1 | sed -E 's/.*"(.*)"/\1/' || true)
[ -n "$IDENTITY" ] || fail "No Developer ID Installer certificate paired with its private key in the Keychain yet. If you have not installed it: double-click developerID_installer.cer in Downloads and add it to the login keychain. (Xcode cannot create this one -- it answers Account Holder only.)"
echo "Installer identity: $IDENTITY"

# Notary credentials, staged the same way as the app signing.
TEAM_ID=""; KEY_ID=""; ISSUER_ID=""
IDS="$SIGN_DIR/signing-ids.txt"
if [ -f "$IDS" ]; then
  TEAM_ID=$(grep '^Team ID:' "$IDS" | sed 's/^Team ID: *//' || true)
  KEY_ID=$(grep '^Key ID:' "$IDS" | sed 's/^Key ID: *//' || true)
  ISSUER_ID=$(grep '^Issuer ID:' "$IDS" | sed 's/^Issuer ID: *//' || true)
fi
P8=$(ls "$SIGN_DIR"/AuthKey_*.p8 2>/dev/null | head -1 || true)

WORK=$(mktemp -d)
trap 'rm -rf "$WORK"' EXIT

# Component plist: the app always lands in /Applications, never
# relocated to a same-named folder elsewhere.
cat > "$WORK/component.plist" <<'EOF'
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<array>
	<dict>
		<key>BundleHasStrictIdentifier</key>
		<true/>
		<key>BundleIsRelocatable</key>
		<false/>
		<key>BundleIsVersionChecked</key>
		<true/>
		<key>BundleOverwriteAction</key>
		<string>upgrade</string>
		<key>RootRelativeBundlePath</key>
		<string>DayLink.app</string>
	</dict>
</array>
</plist>
EOF

# The Desktop shortcut: after the app is in /Applications, leave
# a link on the installing user's Desktop.
mkdir -p "$WORK/scripts"
cat > "$WORK/scripts/postinstall" <<'EOF'
#!/bin/bash
# DayLink installer: leave a Desktop shortcut to the installed app.
USER_NAME=$(stat -f '%Su' /dev/console)
[ -z "$USER_NAME" ] && exit 0
[ "$USER_NAME" = "root" ] && exit 0
USER_HOME=$(dscl . -read "/Users/$USER_NAME" NFSHomeDirectory 2>/dev/null | awk '{print $2}')
[ -n "$USER_HOME" ] || USER_HOME="/Users/$USER_NAME"
if [ -d "/Applications/DayLink.app" ]; then
  ln -sfn /Applications/DayLink.app "$USER_HOME/Desktop/DayLink"
  chown -h "$USER_NAME" "$USER_HOME/Desktop/DayLink" 2>/dev/null
fi
exit 0
EOF
chmod +x "$WORK/scripts/postinstall"

echo "Building the component package..."
# Stage the app in a root folder: this macOS version's pkgbuild
# only accepts --component-plist together with --root.
mkdir -p "$WORK/root"
ditto "$APP" "$WORK/root/DayLink.app" || fail "Could not stage the app for packaging."
# A copy of the app that has been run can carry Python bytecode
# caches (__pycache__) inside the bundle, written by the bundled
# Python while the bridge ran. Files added after signing break
# the app's code seal, and the notary then rejects the whole
# package ("The signature of the binary is invalid" -- hit Dec 8,
# 2026, packaging a copy Brock had connected with). Sweep them
# out of the STAGED copy (the Desktop original is untouched)
# and prove the seal before spending a notary round trip. The
# app itself no longer writes them (PYTHONDONTWRITEBYTECODE),
# so this is a backstop for older or stray copies.
find "$WORK/root/DayLink.app" -type d -name __pycache__ -prune -exec rm -rf {} \; 2>/dev/null
if ! codesign --verify --deep --strict "$WORK/root/DayLink.app" 2>/dev/null; then
  fail "The app's code seal does not verify even after a cleanup sweep. Rebuild DayLink and package the fresh copy before running it, then run this again."
fi
echo "App seal verified for packaging."
pkgbuild --root "$WORK/root" --install-location /Applications \
  --component-plist "$WORK/component.plist" \
  --scripts "$WORK/scripts" \
  --identifier org.brockbrown.daylink.pkg --version 0.9 \
  "$WORK/DayLink-component.pkg" || fail "pkgbuild failed."

echo "Signing the installer package..."
productsign --sign "$IDENTITY" "$WORK/DayLink-component.pkg" "$OUT" || fail "productsign failed."

# Sanity check: the package must actually contain the app
# (about 50 MB compressed). A tiny file means the payload went
# missing -- never send that to the notary. (The first build's
# product archive came out at 13 KB this way and the notary
# rejected it as containing no signed executables.)
PKG_BYTES=$(stat -f %z "$OUT")
if [ "$PKG_BYTES" -lt 10000000 ]; then
  fail "The built package is only $PKG_BYTES bytes -- the app is missing from it. Nothing was submitted."
fi
echo "Package built: $PKG_BYTES bytes"

if [ -n "$P8" ] && [ -n "$KEY_ID" ] && [ -n "$ISSUER_ID" ]; then
  echo "Submitting to Apple notary service (this can take a few minutes)..."
  xcrun notarytool submit "$OUT" --key "$P8" --key-id "$KEY_ID" --issuer "$ISSUER_ID" --wait || fail "Notarization failed."
  xcrun stapler staple "$OUT" || fail "Stapling failed."
  xcrun stapler validate "$OUT" || fail "Staple validation failed."
  echo "Notarized and stapled."
else
  echo "WARNING: notary credentials not staged in Signing/ -- the installer is signed but NOT notarized."
fi

spctl -a -vv -t install "$OUT" || true
echo
echo "Installer built: $OUT"
echo "Size: $(du -h "$OUT" | awk '{print $1}')   SHA-256: $(shasum -a 256 "$OUT" | awk '{print $1}')"
