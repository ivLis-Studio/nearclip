#!/bin/bash
# android_ci.sh <folder for results>: installs the debug build on the running emulator, opens the app and runs every device test.
# InstantCaptureTest is left out: it needs Shizuku, which somebody has to start on the device.
# In screens/ are the pictures that ScreensTest takes of what is new, by language and look, and in screens/failed what was on the screen when a test failed.
set -uo pipefail
cd "$(dirname "$0")/../.."
out="$1"; mkdir -p "$out"; failed=()
apk=android/app/build/outputs/apk; tests=android/app/src/androidTest/java/studio/ivlis/nearclip
# The log of the system pushes out what the app wrote otherwise, before it is read at the end.
adb logcat -G 16M
adb install -r -g $apk/debug/app-debug.apk && adb install -r -t $apk/androidTest/debug/app-debug-androidTest.apk || exit 1

open_app() {
  adb shell am start -W -n studio.ivlis.nearclip/.ui.MainActivity >/dev/null
  sleep 6
  adb exec-out screencap -p > "$out/$1.png"
  adb shell pidof studio.ivlis.nearclip >/dev/null || { echo "FAIL $1: the app does not run"; failed+=("$1"); }
}

open_app start
# Each class by itself, so that a crash in one does not hide the others.
for file in "$tests"/*Test.kt; do
  name=$(basename "$file" .kt)
  [ "$name" = InstantCaptureTest ] && continue
  # The installation allows everything. These two look at what happens without the group "Nearby devices": Bluetooth since Android 12, the local network since 17.
  # Android ends an app that it takes one from, and gives the rest of the group without a question when one of them is left.
  case "$name" in LocalNetworkTest|NearbySectionTest)
    for permission in BLUETOOTH_SCAN BLUETOOTH_CONNECT BLUETOOTH_ADVERTISE ACCESS_LOCAL_NETWORK; do adb shell pm revoke studio.ivlis.nearclip android.permission.$permission > /dev/null 2>&1; done
  esac
  timeout 1500 adb shell am instrument -w -e class "studio.ivlis.nearclip.$name" \
    studio.ivlis.nearclip.test/androidx.test.runner.AndroidJUnitRunner > "$out/$name.txt" 2>&1
  if grep -q '^OK (' "$out/$name.txt"; then
    echo "PASS $name $(grep '^OK (' "$out/$name.txt")"
  else
    echo "FAIL $name"; tail -40 "$out/$name.txt"; failed+=("$name")
  fi
done
open_app end
adb pull /data/local/tmp/nearclip-shots "$out/screens" >/dev/null
adb logcat -d > "$out/logcat.txt"
[ ${#failed[@]} -eq 0 ] || { echo "failed: ${failed[*]}"; exit 1; }
