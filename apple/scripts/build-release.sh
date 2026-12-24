#!/bin/zsh
# Builds a universal (arm64 + x86_64) Release Nearclip.app and zips it into dist/Nearclip-macOS.zip.
#   apple/scripts/build-release.sh                                   signed ad hoc (local use)
#   SIGN_IDENTITY="Developer ID Application: …" NOTARY_PROFILE=<profile> apple/scripts/build-release.sh
#                                                                    Developer ID + hardened runtime, notarized, stapled
# NOTARY_PROFILE is an `xcrun notarytool store-credentials` keychain profile (NOTARY_KEYCHAIN: the keychain holding it
# when it is not the default one, as in the release workflow).
# SIGN_KEYCHAIN: the keychain holding SIGN_IDENTITY when it is not in the search list, or when a locked keychain in the
# list holds the same identity (codesign would otherwise sit on that keychain's password prompt).
set -euo pipefail
cd "$(dirname "$0")/.."
ROOT="$(cd .. && pwd)"
SIGN_IDENTITY="${SIGN_IDENTITY:--}"
command -v xcodegen >/dev/null || { echo "xcodegen is required (brew install xcodegen)"; exit 1; }
xcodegen generate >/dev/null
xcodebuild -project Nearclip.xcodeproj -scheme Nearclip -configuration Release -derivedDataPath build/release \
  -destination 'generic/platform=macOS' ARCHS="arm64 x86_64" ONLY_ACTIVE_ARCH=NO CODE_SIGN_IDENTITY="-" build | tail -3
APP="build/release/Build/Products/Release/Nearclip.app"
EXTENSION="$APP/Contents/PlugIns/NearclipShare.appex"
flags=(--force --sign "$SIGN_IDENTITY")
if [ "$SIGN_IDENTITY" != "-" ]; then
  # An interrupted codesign leaves Nearclip.cstemp behind, and the next signature would seal it in.
  find "$APP" -name '*.cstemp' -delete
  flags+=(--options runtime --timestamp)
  if [ -n "${SIGN_KEYCHAIN:-}" ]; then flags+=(--keychain "$SIGN_KEYCHAIN"); fi
fi
# From the inside out: --deep would take the sandbox away from the share extension, and macOS does not run one without it.
codesign "${flags[@]}" --entitlements MacShare/NearclipShare.entitlements "$EXTENSION"
codesign "${flags[@]}" "$APP"
codesign --verify --deep --strict --verbose=2 "$APP"
codesign --display --entitlements - "$EXTENSION" 2>/dev/null | grep com.apple.security.app-sandbox >/dev/null || { echo "The share extension is not sandboxed"; exit 1; }
mkdir -p "$ROOT/dist"
ZIP="$ROOT/dist/Nearclip-macOS.zip"
ditto -c -k --keepParent "$APP" "$ZIP"
if [ -n "${NOTARY_PROFILE:-}" ] && [ "$SIGN_IDENTITY" != "-" ]; then
  if [ -n "${NOTARY_KEYCHAIN:-}" ]; then
    xcrun notarytool submit "$ZIP" --keychain-profile "$NOTARY_PROFILE" --keychain "$NOTARY_KEYCHAIN" --wait
  else
    xcrun notarytool submit "$ZIP" --keychain-profile "$NOTARY_PROFILE" --wait
  fi
  xcrun stapler staple "$APP"
  ditto -c -k --keepParent "$APP" "$ZIP"
  spctl --assess --type execute --verbose=2 "$APP"
fi
lipo -archs "$APP/Contents/MacOS/Nearclip"
echo "→ $ZIP"

