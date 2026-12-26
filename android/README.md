# Nearclip for Android

The Android app, the shared Kotlin protocol engine and the interop CLI for Nearclip, the universal clipboard that syncs
over the local network and, with Remote connection on, through an embedded Tailscale node (docs/PROTOCOL.md,
docs/DESIGN.md). Native Kotlin + Jetpack Compose / Material 3; no Nearclip server, no Nearclip account.

| Module | What it is |
|---|---|
| `:core` | Pure Kotlin/JVM library (no Android APIs): P-256 / HKDF / AES-GCM over JCA, framing, member / QR / code handshakes, encrypted sessions, the sync engine, persistence, pairing URIs. JUnit 5 tests. |
| `:cli` | Headless peer implementing PROTOCOL §9 for `tools/interop/run.py`. |
| `:app` | The phone app (`studio.ivlis.nearclip`, minSdk 26, compile/target SDK 37). |

## Build

Use the JDK 21 bundled with Android Studio (Homebrew's newer JDKs are too new for Gradle 9.7):

The embedded Tailscale node is a Go library built outside Gradle: run `tailnet/build.sh android` once (Go and the
Android NDK; see ../tailnet/README.md). It writes `app/src/main/jniLibs/{arm64-v8a,armeabi-v7a,x86_64}/libnctailnet.so`
(gitignored); `preBuild` stops with a message when it is missing.

```sh
cd android
export JAVA_HOME="/Applications/Android Studio.app/Contents/jbr/Contents/Home"
./gradlew :core:test                 # every case in spec/, engines talking over loopback, tailnet dialing
./gradlew :cli:installDist           # → android/cli/build/install/cli/bin/cli
./gradlew :app:assembleDebug         # → android/app/build/outputs/apk/debug/app-debug.apk
./gradlew :app:assembleRelease       # R8-minified, unsigned → app/build/outputs/apk/release/
./gradlew :app:lintDebug             # 0 errors, three known warnings
```

`local.properties` points `sdk.dir` at `~/Library/Android/sdk`, which needs `platforms;android-37.0`. The Gradle wrapper (9.7.1) is
checked in; AGP 9.4.1 with built-in Kotlin 2.4.21, Compose BOM 2026.06.01.

### Interop CLI

```sh
android/cli/build/install/cli/bin/cli --state /tmp/peer-a --name "Studio PC" [--port 0]
```

One JSON event per line on stdout, one JSON command per line on stdin, logs on stderr (PROTOCOL §9).
`tools/interop/run.py` finds this path automatically:

```sh
python3 tools/interop/run.py --only swift,kotlin
python3 tools/interop/run.py                       # swift × kotlin × dotnet: 39/39 (incl. remote)
```

### Tests on a device

`app/src/androidTest/…/SensitiveClipTest` runs against the real clipboard and engine: a clip a password
manager marks `EXTRA_IS_SENSITIVE` is never recorded or sent (send-on-open and "Send clipboard"), an
ordinary clip right after it is. `TextToolsOnDeviceTest` repeats the text and photo cases of `spec/` on Android's own
regular expressions, and `OcrTest` reads text in all seven languages with the bundled models.
`GroupFeaturesOnDeviceTest` repeats the cases of PROTOCOL §14 and §15, because a backup from a phone has to open on a computer and a
search has to find the same on both.
`ReceivedFilesTest` and `BackupsTest` write into a document provider of their own (`TestFolder`) that can be full, gone or
choosy (Android 10+).
`LargeViewTest` puts two fingers on a picture and selects part of a text, `PicturesOnDeviceTest` decodes photos that lie on their
side, finds QR codes and makes the pictures of links small, and `ClipboardSweeperTest` clears the real clipboard, or leaves it alone.
`KeywordsTest` types keywords into their editor, looks for them and for the letters of an address, checks that the results have the list for
themselves, and measures the picture of a link in its row. `HistorySearchTest` types in a history of 1,000 items.
`NearbySectionTest` turns "Nearby over Bluetooth" on and reads what stands under it: without the permission, with Bluetooth off, and while it looks. The
permission is only asked for when it is not there, so leave out `-g` when you install the app for it. Before Android 12 the switch must not turn on.
`LocalNetworkTest` walks through everything that asks for the local network, which Android 17 has a permission for, and allows it. That one is in the same group as
the ones for Bluetooth, and Android gives the others without a question once it has one of them. So both tests need a phone where none of the group is allowed.
`ItemMenuTest` reads the menu of an item, and `ScreensTest` takes pictures of what the last two versions changed.

```sh
./gradlew :app:assembleDebug :app:assembleDebugAndroidTest
adb install -r app/build/outputs/apk/debug/app-debug.apk
adb install -r -t app/build/outputs/apk/androidTest/debug/app-debug-androidTest.apk
adb shell am instrument -w -e class studio.ivlis.nearclip.SensitiveClipTest \
    studio.ivlis.nearclip.test/androidx.test.runner.AndroidJUnitRunner
```

## Trying it on the emulator against a CLI peer

The emulator sits behind NAT (its own address is 10.0.2.15; the Mac is 10.0.2.2), so:

* **Phone → Mac** (QR join, Connect by address, member dials): use host `10.0.2.2` and the peer's port.
  For a QR link, replace the `h=` list with `10.0.2.2`:
  `adb shell am start -a android.intent.action.VIEW -d '<nearclip://pair?…&h=10.0.2.2&p=47000&…>'`
  (or `adb reverse tcp:47000 tcp:47000` and `h=127.0.0.1`).
* **Mac → phone** (code pairing with the phone as inviter, member dials to the phone, joining the phone's QR):
  `adb forward tcp:45821 tcp:45821`, then `{"cmd":"pair_code","host":"127.0.0.1","port":45821}`.
  The forward is lost when the emulator reboots.

DNS-SD browsing works on the emulator (real Macs and iPhones on the LAN show up under Nearby); devices on the
LAN cannot reach the emulator's advertised 10.0.2.15, which is an emulator limitation, not an app one.

### Two emulators over Bluetooth

Emulators from API 33 on that run at the same time share a virtual Wi-Fi and a virtual Bluetooth (`netsimd`, one for each `TMPDIR`). On their pretend
mobile network both are 10.0.2.15, so a phone that joins the other one would find itself there. Without it they pair as they would at home:

```sh
adb -s emulator-5590 shell svc data disable              # on both, then pair them and turn on "Nearby over Bluetooth"
adb -s emulator-5590 shell svc wifi disable              # only Bluetooth is left
adb -s emulator-5590 shell dumpsys bluetooth_manager     # what Nearclip has running: Registered App, GATT Scanner Map, GATT Advertiser Map
```

## Remote connection (embedded Tailscale)

Settings › Remote connection › *Sync across networks* starts the node (`runtime/Nearclip.kt`, `core/tailnet/`); *Sign in
with Tailscale* opens the login page in a Custom Tab. The node runs only while the engine runs (pause stops it), and
peers found in the tailnet are dialed 400 ms after the LAN candidates, so Wi-Fi wins when both work.
`runtime/NetInfo.kt` feeds the device's interfaces and default network to the node — Tailscale's own interface lookup
is not allowed for apps (tailscale#17311) — and reports network changes so peers are redialed at once.

* Debug builds only: `files/tailnet-control.txt` (a test control server URL) and `files/tailnet.log`.
* `python3 tools/acceptance/android_remote.py`: the whole flow on emulator-5584 against a throwaway control server
  (Settings shows *On*, Devices shows the Mac as *Connected · Remote*, a clip arrives).
* `python3 tools/acceptance/real_remote.py`: the same against the real Tailscale service; a person approves two sign-ins.
* The native library is about 21 MB per ABI. It is stored compressed in the APK (`useLegacyPackaging`), and the
  installer extracts only the device's ABI.

## Architecture

```
core  ─ crypto/      Crypto.kt (P-256 ECDH, X9.63, HKDF-SHA256, AES-256-GCM, SHA-256), Bytes.kt
      ─ proto/       Framing (u32 length frames), Hello (byte-exact hello JSON), SecureChannel (nonces/counters),
                     Wire (type bytes, 1 MiB chunk frames)
      ─ model/       Group, MemberRecord (LWW merge), Clip, Tombstone, Endpoint, Platform
                     TextTools, ImageLocation, ImageText (PROTOCOL §13; spec/ has the cases)
                     GroupRules, LinkTitles (PROTOCOL §14; spec/ has the cases)
                     Search, LinkPicture (PROTOCOL §15; spec/ has the cases), Composed (NFC without its traps)
                     TextKinds, BankAccount (PROTOCOL §16.5, §17.1; spec/ has the cases)
      ─ pairing/     PairingUri (nearclip://pair build/parse)
      ─ store/       Store abstraction, FileStore (atomic writes), KeyProtector (group-key wrapping hook)
      ─ engine/      NearclipEngine (single engine thread owns all state), MemberSession (reader/writer threads,
                     streamed blob assembly with incremental SHA-256), OpenRequests, Conn, Messages, Persistence,
                     Events, FileTransfers, Backup (the file format of §14.7)
      ─ tailnet/     TailnetNative (JNI to libnctailnet), Tailnet (options/status JSON, the bridge's dial proxy)
      ─ nearby/      The connection over Bluetooth without Bluetooth (PROTOCOL §16.10): NearbyNames, NearbyPlan (what to offer,
                     whom to look for), NearbyFinder (which device is which member), NearbyValues, NearbyBridge
cli   ─ Main.kt      §9 adapter around NearclipEngine + FileStore
app   ─ runtime/     Nearclip (process-wide runtime), SettingsStore, KeystoreKeyProtector (AES-GCM key in the
                     Android Keystore wraps the group key), ClipboardBridge, Discovery (NsdManager +
                     MulticastLock), NetInfo (interfaces + default network for the tailnet node), ImageTools,
                     PhotoOrientation, Notifications, DeviceInfo, PauseTimer, BatteryMonitor, ConnectionCheck,
                     ReceivedFiles, Backups, ImageReader with Ocr and QrCodes, LinkTitleReader with PageReader,
                     ClipboardSweeper, Removals (what can still be undone), BluetoothRadio, LocalNetwork (its permission)
      ─ service/     SyncService (FGS type connectedDevice), SendClipboardTileService, receivers (notification
                     actions, boot)
      ─ ui/          MainActivity + NavHost (onboarding, history, devices, settings, licenses, scan, my QR),
                     SendActivity (transparent, focus-taking: share target, PROCESS_TEXT, tile/notification sends),
                     PauseActivity (the notification's "Pause"), PayApp (the apps that send money), home/, view/ (one
                     item on the whole screen), devices/, pairing/, settings/, onboarding/, components/, theme/
```

**Engine.** One thread owns groups, members, history, tombstones and sessions; sockets use blocking I/O on
per-session reader/writer threads that post into it. It implements the member / QR / code handshakes with
transcript hashing over the exact bytes sent and received, inventory/want catch-up, live forwarding, deletion
tombstones (30 days), member LWW gossip, removal → `left`, the one-session-per-peer rule, the §4.4 duplicate
rule and dialing with back-off (20 s → 5 min). Semantics follow the Swift reference where the text is silent.

**Clipboard.** Incoming live clips from other devices go to the clipboard with `setPrimaryClip` (works from the
service). Our own writes carry a marker in the ClipDescription extras, so they are never sent back. Android 10+
only lets the focused app *read* the clipboard by default; sending therefore happens when Nearclip gains focus ("Send
clipboard when Nearclip opens"), from the FAB, or through the transparent SendActivity (Quick Settings tile,
notification action, share sheet, text-selection menu "Send to my devices").

**Background.** With "Stay connected in the background" on (default), SyncService runs the engine and DNS-SD
(`_nearclip._tcp`, TXT v/id/nm/pf/gt/pm, port 45821 or an OS-assigned fallback) and shows
"Connected to N devices" with **Send clipboard** and **Pause**. When it is off, the engine stops 20 s after
the app leaves the screen.

**What wakes a phone that sleeps.** Nearclip holds no wake lock and sets no alarm, except for the end of a pause. The other devices ping every 15 to 20 s when nothing else happens
(PROTOCOL §3), and each ping wakes the phone. When the first one does, Nearclip pings the others in the same moment (`askOthers`), so that several devices need the phone only once.
In the background it searches only while a device is missing, because Android asks the whole network every 20 s for that.

**Large images.** Sharing or sending an image announces it before it is read and encoded (PROTOCOL §6.6), so the
computers show "Receiving an image from …" right away. A large image on its way here shows a card with its progress
on top of the history; when Nearclip is not open, a quiet banner (channel "Incoming images", no sound) with the
progress in the notification shade turns into "Copied from …" with the thumbnail.

**Links from other devices.** In front, Nearclip opens an `http`, `https` or `tel:` link right away (the dialer does not
call by itself). In the background Android needs a tap, so a notification offers it for ten minutes. Without the
notification permission the other device hears that it failed.

**Received files.** They stay in Nearclip or go to a folder from the system's dialog (`runtime/ReceivedFiles.kt`). On the phone's
storage a file is called `….part` until all of it is on the disk, and the document provider finds a free name. When the folder is gone
or full, files stay in Nearclip and are tried again with the next file and whenever Nearclip comes to the front. What comes
without asking depends on the size and on whether Android reports the network as metered (PROTOCOL §14.6).

**Nearby over Bluetooth.** Off by default, and only from Android 12 on: before that, looking for devices needs the permission for the location.
`runtime/BluetoothRadio.kt` has every call of `android.bluetooth`. One loop starts and ends everything, and what does not work is tried
again after 30 s. The connections go to the engine through a bridge like the one of the tailnet. To save power a phone looks only while
Nearclip is open and a member is missing. In the background it advertises once a second, and only while a member is missing.

**Local network.** Since Android 17 an app needs `ACCESS_LOCAL_NETWORK` to reach devices on the same network. Without it Android drops what is sent there and what comes from there,
and says nothing. So Nearclip neither advertises nor searches then, a search would even open a dialog of the system, and the history, the first start, the notification, the
connection check and a pairing that did not work say what is missing (`ui/NetworkRequest.kt`). `runtime/LocalNetwork.kt` hears at once when it is allowed, also in the settings of the
system, and everybody is called again. When it is taken away, Android ends Nearclip and starts its service anew. Somebody who has allowed Bluetooth gets it without a question.

**The menu of an item.** `ui/home/ClipMenu.kt` has the one order of DESIGN §12.4. A long press opens it as a sheet, on tablets too, with the rest under "More". TalkBack gets all of it
as actions of the row, without a way through the sheet.

**Sending money.** `model/BankAccount.kt` finds the accounts at Korean banks in a text, and `ui/PayApp.kt` is the list of the apps that take one from a link. An app also needs its package in the
`<queries>` of the manifest, or it does not count as installed. The number goes onto the clipboard of this phone first, so it can be pasted when an app changes its links.

**Backup.** `runtime/Backups.kt` holds the steps of a backup or a restore, so they go on through a rotation and the system's dialogs.
The dialog only gives access to the one file, so a backup is written under its final name, and deleted when it stays incomplete.
Android knows no type for `.nearclip`: Nearclip offers itself for files of unknown type and says when one is no backup.

**Text and QR codes in images.** While Nearclip is in front and not in battery saver, it looks into up to 30 images per visit. A
low-priority thread reads the text with Tesseract in the languages chosen in Settings. It is stored with the history and shared with
the other devices. ZXing looks for QR codes, and what they say stays on the phone, encrypted like the history.

**Previews of links.** Off by default. For a link that was copied on this phone, `runtime/PageReader.kt` opens the page once for its title and
then the picture the page names, also from the background service, within the limits of PROTOCOL §14.4 and §15.3. `ImageTools` makes a small
JPEG out of the picture, and nothing else of it is kept. The other devices get both from here.

**Search.** `ui/home/HistorySearch.kt` prepares the texts of the history once and compares them away from the UI thread for every letter that
is typed (PROTOCOL §15.4). A new letter ends the search for the one before. What was found stays on the screen until the next results are there.
An address shows and is found with its letters ("…/wiki/대한민국" for "…/wiki/%EB%8C%80…", `Format.legible`). The clipboard, other apps and the
large view get it as it was copied.

**Codes and sensitive text on the clipboard.** `runtime/ClipboardSweeper.kt` clears a code when it expires and sensitive text after
3 minutes, when nothing else was copied since. On Android 10+ Nearclip only sees that with the focus or while instant capture
listens. Otherwise it clears as soon as one of its windows has the focus. What is due is kept over a restart.

**Security.** The group key is stored wrapped by a non-exportable AES-256-GCM key in the Android Keystore
(`state.json` contains `"keyProtection":"android-keystore"`). Backups and device transfer exclude app data.
Clips marked sensitive by password managers are never recorded or synced.

## Optional instant capture (Shizuku)

Settings › Sync › **Bring copies into Nearclip instantly** is off by default. Tap it for an explanation and
install → start → allow steps. Only explicitly enabling it (or granting Shizuku permission from this flow) turns
it on; it also enables Stay connected in the background. The existing send paths keep working without Shizuku.

* Android 10+: Shizuku API 13.1.5 starts an opt-in UserService under the shell identity. Framework reflection
  stays in that separate process; the app uses its own AIDL and does not patch ART or include an API-bypass SDK.
  Pausing, opting out, or losing the client stops the listener and destroys the UserService.
* Android 8–9: background reads use the public clipboard API and need no Shizuku.
* Text and links only. URI-backed images/files are not read through Shizuku; use share/open/send for images.
* Description metadata filters sensitive and Nearclip-origin copies before fetching content. The fetched data's
  flags are checked again; timestamps deduplicate with send-on-open, and pause/opt-out unregister the listener.
* Shizuku stops after reboot on non-root devices. Its death updates the row and background notification, and
  restarting it reconnects the listener automatically.
* Android 12+ may show “Shell pasted from your clipboard” per copied item. The sheet explains this; Nearclip
  does not change Android's global clipboard-access notification setting.

Live test: with Shizuku started and Nearclip allowed on emulator-5584,
`python3 tools/acceptance/android_capture.py` pairs a temporary Swift peer and copies real text in Contacts.
`InstantCaptureTest` exercises the real background clipboard/engine for sensitive flags, own markers, pause,
resume and opt-out (run with `adb shell am instrument -w -e class studio.ivlis.nearclip.InstantCaptureTest
studio.ivlis.nearclip.test/androidx.test.runner.AndroidJUnitRunner` after installing the debug test APK).

## Limits (by design)

* Text up to 4 MiB, images (PNG/JPEG) up to 32 MiB live / 16 MiB in catch-up (PROTOCOL §7 limits); larger text
  is kept locally as "Too large to sync".
* Default clipboard reads need window focus on Android 10+. Instant background text capture is optional and
  requires Shizuku; images still use the existing open / tile / notification / share send paths.
* Pins are local (PROTOCOL §6.3); "Clear history" deletes every clip, pinned ones included, on all devices.

See `NOTES.md` for the worklog, verification evidence and the spec interpretations taken.

