#!/bin/bash
# Run on an ephemeral macOS runner. Keep distribution identities available only for archive and export.
set -euo pipefail
cd "$(dirname "$0")/../.."
: "${ASC_KEY_PATH:?App Store Connect key required}" "${ASC_KEY_ID:?}" "${ASC_ISSUER_ID:?}" "${RUNNER_TEMP:?}"
case "$PLATFORM" in
  IOS) scheme=NearclipiOS; destination=generic/platform=iOS ;;
  MAC_OS) scheme=NearclipAppStore; destination=generic/platform=macOS ;;
  *) echo "Expected IOS or MAC_OS" >&2; exit 1 ;;
esac
archive="$RUNNER_TEMP/Nearclip-$PLATFORM.xcarchive"
options=tools/release/ExportOptions-AppStore.plist
auth=(-allowProvisioningUpdates -authenticationKeyPath "$ASC_KEY_PATH" -authenticationKeyID "$ASC_KEY_ID" -authenticationKeyIssuerID "$ASC_ISSUER_ID")
archive_args=(DEVELOPMENT_TEAM="${APPLE_TEAM_ID:?}" "${auth[@]}")

if [[ -n "${ASC_DISTRIBUTION_P12_B64:-}" || -n "${ASC_INSTALLER_P12_B64:-}" ]]; then
  : "${ASC_DISTRIBUTION_P12_B64:?Apple Distribution certificate required}" "${ASC_SIGNING_PASSWORD:?}"
  if [[ "$PLATFORM" == MAC_OS ]]; then
    : "${ASC_INSTALLER_P12_B64:?Mac Installer Distribution certificate required}"
  fi
  umask 022
  "$RUNNER_TEMP/submit-env/bin/python" tools/release/apple_profiles.py
  options="$RUNNER_TEMP/ManualExport.plist"
  # Build with the same profiles used for export. No development certificates are needed.
  archive_args=(DEVELOPMENT_TEAM="$APPLE_TEAM_ID")
  umask 077
  dir=$(mktemp -d "$RUNNER_TEMP/nearclip-export.XXXXXXXX")
  kc="$dir/upload.keychain-db"
  unlock=$(uuidgen)
  prior=()
  while IFS= read -r path; do
    [[ -z "$path" ]] || prior+=("$path")
  done < <(security list-keychains -d user | sed -E 's/^[[:space:]]*"//;s/"$//')
  [[ ${#prior[@]} -gt 0 ]] || { echo "No default keychain found" >&2; exit 1; }
  cleanup() {
    security list-keychains -d user -s "${prior[@]}" || true
    security delete-keychain "$kc" || true
    rm -f "$dir/identity.p12"
    rmdir "$dir" || true
  }
  security create-keychain -p "$unlock" "$kc"
  trap cleanup EXIT
  security set-keychain-settings -lut 3600 "$kc"
  security unlock-keychain -p "$unlock" "$kc"
  import_signer() {
    printf '%s' "$1" | base64 -D > "$dir/identity.p12"
    security import "$dir/identity.p12" -k "$kc" -P "$ASC_SIGNING_PASSWORD" \
      -T /usr/bin/codesign -T /usr/bin/productbuild -T /usr/bin/productsign
    rm -f "$dir/identity.p12"
  }
  import_signer "$ASC_DISTRIBUTION_P12_B64"
  if [[ "$PLATFORM" == MAC_OS ]]; then import_signer "$ASC_INSTALLER_P12_B64"; fi
  security set-key-partition-list -S apple-tool:,apple: -s -k "$unlock" "$kc" >/dev/null
  security list-keychains -d user -s "$kc" "${prior[@]}"
  unset ASC_DISTRIBUTION_P12_B64 ASC_INSTALLER_P12_B64 ASC_SIGNING_PASSWORD unlock
fi

# Installer payloads are owned by root on the destination Mac. Keep the private
# keychain's permissions confined to signing material, never app resources.
umask 022
xcodebuild -project apple/Nearclip.xcodeproj -scheme "$scheme" -configuration Release -destination "$destination" \
  -archivePath "$archive" "${archive_args[@]}" archive | tail -30
if [[ "$PLATFORM" == MAC_OS ]]; then
  app="$archive/Products/Applications/Nearclip.app"
  # Resources copied with their source mode must also be readable by all users.
  chmod -R a+rX "$app"
  codesign --verify --deep --strict "$app"
  # App Store Connect takes neither of them without the sandbox, and macOS does not run the share extension without it.
  for bundle in "$app" "$app/Contents/PlugIns/NearclipShare.appex"; do
    codesign --display --entitlements - "$bundle" 2>/dev/null | grep com.apple.security.app-sandbox >/dev/null || { echo "$bundle is not sandboxed" >&2; exit 1; }
  done
fi
xcodebuild -exportArchive -archivePath "$archive" -exportOptionsPlist "$options" \
  -exportPath "$RUNNER_TEMP/export-$PLATFORM" "${auth[@]}" | tail -20
