# Nearclip Android — worklog

Running notes so work can resume after a context reset. Newest entries at the bottom of each section.

## Layout
- core/  pure Kotlin/JVM: crypto, framing, handshakes, sessions, engine, file store, pairing URI. JUnit 5 tests.
- cli/   PROTOCOL §9 headless peer (installDist → cli/build/install/cli/bin/cli).
- app/   Compose app (studio.ivlis.nearclip).

## Toolchain decisions
- Gradle 9.7.1 wrapper (generated from the cached distribution), AGP 9.4.1 (built-in Kotlin), Kotlin 2.4.21.
- JAVA_HOME = Android Studio JBR 21. Homebrew JDK 27 is too new for Gradle.
- Compose BOM pinned to 2026.06.01 (UI 1.11.4, M3 1.4.0): 2026.08.00+ needs compileSdk 37 (task requires 36).
- core-ktx 1.18.0 (1.19 needs compileSdk 37), activity-compose 1.13.0, lifecycle 2.10.0, navigation 2.9.8, CameraX 1.5.3, ZXing 3.5.4.

## Engine design
- One engine thread (ScheduledThreadPoolExecutor(1)) owns all state; sockets use blocking I/O on worker threads.
- Session reader hands JSON messages to the engine synchronously (call{}), chunks are streamed to a temp file with
  incremental SHA-256 on the reader thread; writer prefers JSON messages over blob chunks.
- Semantics aligned with the Swift reference (apple/NearclipKit/Sources/NearclipKit/Node.swift):
  monotonic ts = max(now, newestLocalTs+1); apply = live && src != me && ts > newestLocalTs;
  deleted events for every fresh tombstone (also own deletes); list = current group only;
  server remembers (observed remote IP, first advertised port) as the client's endpoint;
  inviter bumps joiner record updatedAt = max(now, old+1); joiner bumps own record after joining.
- Extra (documented): joiner announces removed=true to its old group before switching (if it had peers).
  (Clear history deletes every clip incl. pinned ones — changed in session 2 to match PROTOCOL §6.3.)

## Commands / status
All commands run from android/ with JAVA_HOME="/Applications/Android Studio.app/Contents/jbr/Contents/Home".

- 2026-10-24 ./gradlew :core:test → 22 tests green (VectorsTest 12 incl. every frame payload + SAS 231291, ModelTest 5,
  LoopbackTest 5: QR pairing + text both ways + 2.6 MB 3-chunk image + delete + restart catch-up (text + image) +
  removal → left; code pairing decline/accept + catch-up + rename gossip; 3-node mesh forwarding of clips and deletes;
  duplicate dials collapse to one session; single-use tickets + group isolation).
- ./gradlew :cli:installDist → cli/build/install/cli/bin/cli (path auto-detected by tools/interop/run.py).
- python3 tools/interop/run.py --only swift,kotlin → 9/9; full run with dotnet → 24/24 (all mesh permutations).
- ./gradlew :app:assembleDebug → app/build/outputs/apk/debug/app-debug.apk (no warnings after cleanup).
- Gradle file watching disabled (org.gradle.vfs.watch=false): two idle daemons spun at 250–570 % CPU in this shared folder
  and blocked new builds; they had to be killed with SIGKILL.

## Emulator
- New AVD nearclip_pixel_api36 (pixel_9, system-images;android-36.1;google_apis;arm64-v8a); avdmanager wrote
  placeholder values (<build>, <temp>) that were fixed in its config.ini; hw.keyboard=yes, virtualscene back camera, 3 GB.
- Started headless: emulator -avd nearclip_pixel_api36 -no-window -no-audio -no-boot-anim -gpu swiftshader_indirect -port 5584
  → serial emulator-5584. Log: /tmp/nc-emulator.log.

## Session 2 (2026-10-24, after context compaction)

### Changes
- Theme: custom Typography with LineBreak (titles Balanced, body HighQuality, both WordBreak.Phrase) — Korean no
  longer strands syllables ("…확인하세 / 요", "클 / 립보드"). LocalContentColor = onSurface so screens drawn outside
  a Scaffold (onboarding) are not black-on-dark.
- Clear history now deletes every clip incl. pinned ones (PROTOCOL §6.3; Swift/Windows do the same); copy updated.
- Korean strings aligned with apple/tools/ko.json wherever the concept exists (87 shared strings identical):
  클립 (not 항목), 받은 클립 자동으로 복사, 영구 보관, 종단 간 암호화, 휴대폰, 암호 관리자, 재개, 기기 추가하기, etc.
- Devices: "Leave my devices" hidden while the group has no other devices.
- Add device sheet + onboarding step 3 show "Name on your other devices · <name> · Rename" (rename before pairing).
- Licenses: the Apache text is reflowed into paragraphs (was 76-column hard-wrapped monospace).
- MemberSession lock: java.lang.Object monitor → ReentrantLock + Condition (removes the Kotlin warning).
- Lint: fixed NewApi (RELEASE_OR_CODENAME on 26–29), LocalContext resource reads → LocalResources/stringResource,
  KTX toUri, removed 41 unused drawables + unused string (moved to /tmp/nc-trash), mipmap-anydpi-v26 → mipmap-anydpi,
  BatteryLife suppressed at the single user-initiated call (Actions.requestUnrestrictedBattery) with rationale,
  app/lint.xml ignores only OldTargetApi / compileSdk-37 (the brief fixes SDK 36). Result: "No issues found."
- New instrumented test app/src/androidTest/…/SensitiveClipTest.kt (androidx.test core/runner 1.7.0, ext-junit 1.3.0).

### Verification (emulator-5584, AVD nearclip_pixel_api36, Android 16)
- ./gradlew :core:test :cli:installDist :app:assembleDebug :app:assembleRelease :app:assembleDebugAndroidTest
  :app:lintDebug → BUILD SUCCESSFUL; core 22/22 (Loopback 5, Model 5, Vectors 12); lint "No issues found.".
- python3 tools/interop/run.py --only swift,kotlin → 9/9; python3 tools/interop/run.py → 24/24.
- SensitiveClipTest on the emulator: OK (1 test) twice; peers received only the ordinary clip.
- Release APK (R8, signed with the local debug key via apksigner into /tmp): live receive + share-send + image
  receive + My QR + scanner + settings worked, no crash in logcat -b crash.
- 6.4 MB PNG (7 chunks) from Swift: SHA-256 on the phone = sender's (475df81b…); Save image → Pictures/Nearclip/
  (MediaStore row, 6418904 bytes, "Saved to Pictures.").
- Reboot: SyncService came back as FGS type 0x10 via the boot receiver; peers saw peer_up without opening the app.
- Clear history from Settings: Swift and Kotlin peers emitted deleted for all 11 clips (incl. pinned), Swift list = [].
- Leave my devices: peers got members with Pixel 9 removed:true + peer_down; phone shows a fresh solo group.
  Re-joined through a fresh Swift QR link; the Kotlin peer converged on the record after connecting (LWW).
- Screenshots of every screen (in the repository until 1.8, docs/screenshots/android). All contact sheets inspected.

### Emulator / peers
- Peers in /tmp/nc-peers.ENAfv8 (mac = Swift :47000, pc = Kotlin :47001, imac = Swift :47002, solo group).
- adb forward tcp:45821 tcp:45821 must be re-added after an emulator reboot.

### Protocol issue found (reported to the lead, not changed unilaterally)
Stale tombstone re-removes a re-added device. Repro (/tmp/nc-stale-tombstone.py, uses tools/interop/run.py's Peer):
A+B paired; C paired; A removes C (B stores the tombstone); B goes offline; C re-joins via A's QR (same device id,
A bumps C's record); A goes offline; B restarts; C dials B → B's attach sees C's tombstone → bye removed (§4.3)
→ C leaves again ("left", reason "removed"). Same result for swift/swift/swift, kotlin/kotlin/kotlin and
swift/dotnet/kotlin. Fix options: rotate the device id when a device leaves/is removed (no wire change), or exchange
welcome + member LWW merge before deciding on bye removed.

## Remote connection (2026-10-24)

- Engine: tailnet discovery matches peer hostnames `nearclip-<slug>-<id8>`; candidates are raced (LAN first, tailnet
  +400 ms) through the bridge proxy, or directly when the OS already has a tailnet address; 6 LAN + 2 tailnet endpoints
  remembered; `networkChanged(netInfo)` redials at once. `:core:test` 24/24.
- App: SettingsStore.remoteEnabled, runtime/NetInfo.kt, RemoteRows in Settings, route text in Devices, suggestion
  link, Custom Tab sign-in, licenses section for the embedded node (assets/THIRD_PARTY_NOTICES.txt from
  tailnet/notices). Proguard keeps TailnetNative.
- tsnet panicked inside the app sandbox ("no safe place found to store log state"): the bridge now sets
  TS_LOGS_DIR to the node's directory. Found on the emulator; fixed in tailnet/bridge/bridge.go.
- Verified on emulator-5584 (tools/acceptance/android_remote.py, throwaway control server): Settings "켜짐 · …",
  Devices "MacBook Pro · 연결됨 · 원격", clip from the LAN-unreachable peer shown and applied to the clipboard.
- Real service (login.tailscale.com, real account, tools/acceptance/real_remote.py): emulator and macOS app signed in,
  Devices "남준서의 MacBook Pro · 연결됨 · 원격", clips both ways, direct WireGuard path; sign-out expires the node key.
- The test AVD runs with -no-snapshot-save: restarting the emulator returns the app to its quick-boot snapshot
  (06:26 group), which silently undoes later pairings. Re-pair after an emulator restart (real_remote.py --pair).

## Opt-in Shizuku instant capture (2026-10-24)

- Android 1.0.1, versionCode 2. Sync settings now contains "복사한 항목 바로 Nearclip에 불러오기", default false.
  Tapping it opens install → start → allow guidance. Existing permission does not activate it until Turn on is tapped;
  granting permission from this setup flow activates it. Enabling also enables Stay connected. Switch has a TalkBack label.
- Reviewed ClipStack's ShizukuManager/ShizukuClipboardService at commit 934eb9c:
  https://github.com/liliangxing/ClipStack . Reference for install/start/permission and binder lifecycle; no code copied.
  The original binder-wrapper integration was replaced on 2026-11-28 with Shizuku's documented UserService.
  Only the privileged helper reflects the framework clipboard API; the app uses its own AIDL interface.
  The helper is non-daemon, stops on pause/opt-out/client death, and filters sensitive/own-origin clips.
- Shizuku API/provider 13.1.5 (MIT). The old HiddenApiBypass dependency was removed for Google Play ART
  compatibility. No runtime patching or ART layout assumptions remain.
- Description-first checks skip own/sensitive clips without content access. Recheck the fetched ClipData flags to
  cover a change between metadata and data reads. Text/links only; no content/file URI reads through shell grants.
  Capture stops while paused, opted out, or when neither UI nor SyncService is active.
- Binder death updates setup and persistent notification ("Shizuku 꺼짐"); restarting Shizuku restores readiness
  without toggling the setting. Non-root users restart Shizuku after reboot. Android's Shell paste-access toast was
  observed and is explained in the sheet. Nearclip does not change global Android privacy settings.
- Verification: debug/release build, lintRelease (no issues), existing core test task (24 tests, up-to-date).
  New InstantCaptureTest against the live Android 16 clipboard/engine: OK (1 test), covering background text capture,
  sensitive/own-marker exclusion, pause/resume and opt-out. Existing SensitiveClipTest: OK (1 test).
- `tools/acceptance/android_capture.py`, debug and signed R8 release on emulator-5584 + Swift LAN peer:
  off → no background send; opt-in → real Contacts copy received exactly once at peer; incoming text reaches Nearclip
  without echo; opt-out → no background send. Uses UI rather than run-as so the signed release is testable.
  Contacts formats names during input, so compare the actual field contents with the peer payload.
- Release 1.0.1 installed in place on emulator; same signer as the previous APK (SHA-256 fecc2790…759cb46).
  Tested Shizuku server termination → settings + notification update, then restart → ready again, on the release.
  Galaxy S25 and other Android/OEM versions remain untested.
- `dist/Nearclip-Android.apk` replaced with the signed release. Prior APK is recoverable from
  ~/.Trash/Nearclip-Android-previous.Nm6hF0/Nearclip-Android.apk. macOS installed app and pairing window left untouched.

## Large-image progress (2026-10-24, PROTOCOL §6.6)

- Android 1.0.2, versionCode 3. Engine: `incoming` announcements, one transfer per clip id (preparing / receiving /
  failed: cancelled, disconnected, corrupt, timeout after 60 s without progress), failing only when no session still
  brings the clip. CLI: `transfer` / `announced` events, `announce_image` / `cancel_image`, `send_image` with `id`.
- Sending: `sendImage(uri)` announces before reading and encoding, and cancels when the image cannot be read.
- Receiving in the app: a card on top of the history ("MacBook Pro에서 이미지 받는 중…", indeterminate with "준비 중…",
  then "3.1 / 10.6 MB"), only for transfers still running after 0.3 s; the clip takes its place. Failures: snackbar.
- Outside the app: channel `incoming_images` (high importance, no sound or vibration): a banner when it starts, quiet
  progress updates, then a "…에서 복사됨" banner with the thumbnail (decoded off the main thread) for 4 s, or
  "이미지를 받지 못했습니다 · …에서 다시 복사해 보세요."
- Found while testing: NotificationCompat's setSilent puts notifications into a "silent" group, which bundled the
  progress notification with the persistent one and hid the bar. The channel is silent instead, and the transfer
  notifications do not call setSilent. (The first channel id, `transfers`, only ever existed in debug builds.)
- `tools/acceptance/android_transfer.py` on emulator-5584 with a Swift peer at `--pace 900000`: announce and cancel
  in the app, card progress 5.2 / 10.6 MB then the clip, background start banner + progress in the shade + "Copied
  from" banner with the thumbnail, background failure banner, in-app failure snackbar, and an image shared into
  SendActivity announced first (the peer saw `preparing`, the size 0.2 s later, then the clip with the same id). The
  shell cannot grant MediaStore or document URIs to the app, so the test serves the image from the debug app's own
  FileProvider (run-as). lintRelease: no issues; core tests 24/24.
- `dist/Nearclip-Android.apk`: signed release 1.0.2 (sha256 39e14649…), same signer; the 1.0.1 APK is in
  ~/.Trash/nearclip-apk-1.0.1.Nq8oXJ/.

## Nearclip 1.4 (2026-12-11, PROTOCOL §12, DESIGN §7)

- Core: SensitiveText (port of spec/sensitive.py, vectors through the `nearclip.sensitiveVectors` property), clear
  markers, receipt2 refusals, pin1 and snippets, html/rtf, sensitive expiry with tombstones, fileclip1 batches,
  repair state (rekeyedAt, lastSession; grace 30 s, 0 in tests and the CLI), storage usage, NFC file names (§6.8).
  Tests: SensitiveTextTest, HistoryFeaturesTest (fake clocks where time matters).
- Dependencies: androidx.biometric 1.1.0 (1.4.0 needs compileSdk 36.1); Tesseract4Android 4.9.0 standard flavor,
  `cz.adaptech.tesseract4android:tesseract4android` as in its README, from JitPack limited to that group. No consumer
  R8 rules ship with it, so proguard-rules.pro keeps its JNI classes. tessdata_fast eng/kor (commit 8741641) live in
  assets/tessdata and are copied to filesDir/tesseract once per versionCode.
- Phones never paste a received batch (`pastesCopiedFiles = false`); "Receive copied files automatically" is off by
  default. App lock uses BIOMETRIC_WEAK | DEVICE_CREDENTIAL; MainActivity is a FragmentActivity.
- Verified: :core:test 48/48; interop 1.4 scenarios swift+kotlin 28/28 and dotnet+kotlin 28/28; older scenarios with
  all three 60/60; remote 9/9; lintDebug 0 errors (1 old DiscouragedApi warning). On AVD nearclip_14 (pixel_9,
  android-36.1 google_apis arm64, port 5600, Shizuku installed, no screen lock): SensitiveClipTest, OcrTest and
  InstantCaptureTest OK; Copy text also works in an R8 release signed with the debug key.
- Size (release APK, compressed): Tesseract libs 3.17 MB arm64-v8a, 2.88 MB armeabi-v7a, 3.40 MB x86_64; tessdata
  3.09 MB; dex +0.25 MB. Copy text writes 5.8 MB of models to app storage on first use.

## 1.4.1 (2026-12-11)

- Android 1.4.1, versionCode 9. A copied batch that waits on the phone declines the same member's older waiting
  batches (PROTOCOL §12.7); before, every Finder or Explorer copy stayed "offered" and after 200 files every offer,
  copied or sent, was declined, while the sender's journal filled up too.
- App lock: the timer follows MainActivity (the share sheet, tile and Send screens no longer restart it, a rotation
  is not leaving), and a lock left on after the screen lock was removed can be switched off.
- Verified: :core:test including newerWaitingCopyReplacesOlder; R8 release signed with the upload key launched,
  rotated and resumed on AVD nearclip_pixel_api36 without a crash.

## Nearclip 1.6 (2026-12-24, PROTOCOL §5.3 and §13, DESIGN §8)

- Core: model/TextTools, model/ImageLocation, model/ImageText, engine/OpenRequests; battery, image text and connection
  check in NearclipEngine. The CLI has every command and event of §13. Tests: TextToolsTest, ImageLocationTest,
  DeviceFeaturesTest, MergeTest (merges of 5.3), with the base class EngineTest.
- Texts and photos from outside must not hurt: colors are parsed by hand and the link and email patterns do not backtrack
  (the reference's take seconds on some texts and overflow the JVM's stack). Month names spell out both cases, because
  Kotlin's IGNORE_CASE and Android's regex engine fold a long s to an s. TextToolsOnDeviceTest runs spec/ on the device.
- Undo (§8.3) needs certainty about what was on the clipboard: with the focus Nearclip's mark or the timestamp, without it
  instant capture that listened without a gap. Otherwise there is no offer.
- Pause for a while: the end is stored. A coroutine ends it on time while the phone is awake, setAndAllowWhileIdle wakes a
  sleeping one, and start, service start and coming to the front check it again. "Pause" on the notification opens
  PauseActivity, which may show on the lock screen (showWhenLocked).
- Image text: ImageTextReader starts 3 s after Nearclip comes to the front, gives a new image 8 s in which a result from
  another device can arrive, and reads one image at a time on a thread of background priority. Results below a mean
  confidence of 40 count as "no text": pages and screenshots gave 79-95, noise 34-54 (seen with other page modes; the one in
  use found nothing in the test photos). Tesseract's page analysis sometimes skips a short paragraph, in "Copy text" as well.
- FLAG_SECURE is on the activities; Compose dialogs, sheets and menus take it over when they open.
- Found on the emulator: Android groups three link notifications by itself, and a tap on its group opens Nearclip and
  removes all of them, so they have a group of their own. A row inserted on top of a LazyColumn is outside the viewport.
  The old translucent theme gives a dialog black bars and no dimming (hence Theme.Nearclip.DialogOnly).
- Verified on AVD nearclip16k (pixel_9, android-36 google_apis arm64, port 5580) against Kotlin CLIs: the features of
  DESIGN §8 in English, German and Korean, light and dark, with letters at 200 %, App lock, and the R8 release signed with
  the debug key. mDNS was blocked in the emulator with iptables so that it did not show up on the network.
- Not verified: undo while instant capture listens (needs Shizuku), dragging a filled-in snippet to another app, the event
  inside Google Calendar (it asks for an account; the intent is tested), "blocked" in the connection check on a phone
  (unit test only), the pause dialog on the lock screen, real Doze, Android 8 to 15.

## Nearclip 1.7: engine, devices, files and backup (2026-12-25, PROTOCOL §14, DESIGN §9.11 to §9.14)

- Core: model/GroupRules, model/LinkTitles, engine/Backup; rules, folders, titles and retention per kind in NearclipEngine, limits
  and Wi-Fi in FileTransfers. The CLI has every command and event of §14. Tests: GroupRulesTest, LinkTitlesTest,
  GroupFeaturesTest, FileReceptionTest, BackupTest.
- Restored items have a limit of 1,000 of their own: they are older than the rest and would be the first to go. An older deletion
  that arrives later gives one a new id. A deletion of the new id always counts, because the other clock may be behind.
- A file for several devices is stored once and goes with the last transfer that needs it. What no transfer needs is deleted at the
  start: when Android ended Nearclip while it took in a file, half of it used to stay for ever.
- Received files: only the folder's own name and address are kept, with the time it was chosen. What was complete before stays in
  Nearclip. The document being written is remembered, so what is left of it goes at the next start. A file the folder does not take
  although it takes others stays in Nearclip until the next start and does not count as a problem of the folder.
- Backup: Android's dialog gives access to one file, so the backup cannot be written next to it. An older backup that cannot be
  opened for writing is left alone. PBKDF2WithHmacSHA256 takes the password as UTF-8 on Android, which GroupFeaturesOnDeviceTest
  checks with a Korean one.
- Rules: phones have no switch for copied files, so a rule made here keeps them on unless everything is off, like the Mac's.
- Titles: a public name whose DNS answer points into the local network is still asked, because only a server with a valid certificate for that name ever sees the
  request. The host is checked as it is written and as IDN.toASCII gives it: "192.168.0.１" is 192.168.0.1.
- Images: as history the clip message goes out right before its chunks, because versions before 1.7 lose what is announced beyond 16. An image
  that is sent again while the first attempt is on its way follows it. A receiver would take the chunks of one for those of the other.
- Devices that send nonsense (HostileTest): times count from 1 to 2^53 - 1, 20,000 deletions and 1,000 members are kept, eight images of a
  device are put together at a time, and a deletion that is forgotten at once is not passed on, or it would travel in circles.
- ReceivedFilesTest and BackupsTest replace the system's providers with ContentResolver.wrap() (Android 10+), which needs no
  permission and no dialog.
- Verified: :core:test 144/144; interop with the final CLI 38/38 alone, 56/56 with Swift, 56/56 with C# (§14, files and copied
  files) and 40/40 with 1.6; "check" failed once with "unreachable" while other suites ran, and passed in the seven runs after it.
  2,500 items back up in 0.2 s and come back in 0.4 s; 696 MB of images with a heap of 200 MB. spec/backup.py reads the files of the
  CLI. The device tests of this part passed on the JVM with Robolectric in a copy of the project, where the screens were also looked
  at: English, German, Spanish, Japanese and Korean, light and dark, letters at 200 %, a tablet and a phone on its side.
- Not verified: all of it on an emulator or a phone, among it the device tests, the system's dialogs, App lock before a backup,
  opening a .nearclip file from another app, a memory card or a cloud as the folder, and a real change from Wi-Fi to mobile data.

## Nearclip 1.7: history, images and links (2026-12-25, PROTOCOL §14, DESIGN §9.3 to §9.10, §9.17, §9.18)

- Language models: tessdata_fast at commit 87416418657359cb625c412a48b6e1d6d41c29bd, which eng and kor came from too. The files match
  the git blobs of that commit. Bytes and SHA-256:

      eng      4113088  7d4322bd2a7749724879683fc3912cb542f19906c83bcc1a52132556427170b2
      kor      1677415  6b85e11d9bbf07863b97b3523b1b112844c43e713df8b66418a081fd1060b3b2
      jpn      2471260  1f5de9236d2e85f5fdf4b3c500f2d4926f8d9449f28f5394472d9e8d83b91b4d
      chi_sim  2469156  a5fcb6f0db1e1d6d8522f39db4e848f05984669172e584e8d76b6b3141e1f730
      chi_tra  2366642  529c5b5797d64b126065cd55f2bb4c7fd7b15790798091b1ff259941a829330b
      spa      2294433  6f2e04d02774a18f01bed44b1111f2cd7f3ba7ac9dc4373cd3f898a40ea6b464
      deu      1525436  19d219bbb6672c869d20a9636c6816a81eb9a71796cb93ebe0cb1530e2cdb22d

  The five new ones add 6.9 MB to the APK. Only the chosen ones are copied to app storage, all seven take 16.9 MB there.
- Reading text: on 28 pages like those people copy (articles, chats, settings, receipts, photos of them) the search of 1.6 found 42 %
  of the Korean text, 95 % English, 80 % Japanese and 78 % Chinese. Now it is 92, 100, 90 and 97 %. Four things made the difference.
  The picture is gray before Tesseract gets it, because it looks at each color by itself and lost yellow chat bubbles. It is read as one
  column. Vertical writing is not looked for, because even lines of Korean were taken for it. Only lines with a confidence of 60 or
  more count, so ten photos without text give 0 to 3 invented characters. "Copy text" tries real columns first, for their order.
- The first language decides for all of them how spaces are read, so an East Asian one goes first and English last. English next to
  Traditional Chinese costs about 3 % there.
- Median time for one page on the emulator (Mac with Apple silicon, one thread) with 1, 2 and 7 languages: English 617, 673 and
  1226 ms, Korean and English mixed 569, 1294 and 2361 ms. OcrTest measures it with -e measure true.
- Images that 1.6 read as empty are read once more after the update. A wrong text that 1.6 found stays: the first text counts (§13.4).
- Large view: pictures are decoded at the size of the window, and the visible part again when it is looked at closely, so 100 megapixels
  are sharp at 800 % without their 400 MB. A text is a TextView that lays out 32,000 characters at a time, because all of 4 MB at
  once freezes the app for seconds.
- Android's decoders ignore the EXIF orientation. PhotoOrientation reads it, for thumbnails as well.
- service call clipboard 4 reads the clipboard in tests, but as the shell user (su 2000): for root Android empties it.
- Release APK 48.6 MB instead of 40.1. The build machine had no NDK to strip libnctailnet.so, which is 1.1 MB of the difference.
- Verified on AVD nearclip16k (pixel_9, android-36 google_apis arm64, port 5580) against Swift CLIs and a Kotlin CLI of 1.6: 42 device
  tests, two of them against a peer of their own, the screens in Korean and English, light and dark, with letters at 200 % and on the
  side, App lock, hiding from screenshots, titles from the real network in front and in the background, clearing after 3 minutes in
  front and later after the background, retention with the clock two days ahead, and an update from 1.6.0 to the R8 release.
  From the part above: a backup and a restore through the system's dialogs with a Korean password, a .nearclip file opened from the
  Files app, App lock before both, a folder for received files that was away for a while, and a rule that keeps a link from a device.
- Not verified: clearing the clipboard while instant capture listens (needs Shizuku), TalkBack by ear, Android 8 to 15, a real phone.

## Nearclip 1.7.0: the release build (2026-12-25)

- `tools/acceptance/android_release.py` installs the signed APK of the release before, sets it up and pairs it with a CLI peer. Then it
  installs the new APK over it and uses everything once, with adb and uiautomator alone, because R8 renamed what an instrumented test
  would look for. A crash or an "isn't responding" fails the step it happened in. It removes Nearclip first, so it only runs on an
  emulator. release-check.yml runs it on API 34 and 29.
- `tools/acceptance/android_apk.py` looks into the APK without a device, in ten seconds: classes of the manifest, native methods, what
  proguard keeps, services, classes loaded by name, 16 KB pages, language models and notices.
- 1.7.0 passed both over the real 1.6.0, on Android 10 and 14. The bundle for Google Play has the same classes.dex, libraries and assets
  as the APK, and the split APKs that bundletool makes out of it work too.
- An update while Nearclip waits in the background: R8 gives the classes of a saved screen other names in every build. Android drops the
  old state, so the history opens with "All". Nothing crashes on Android 10, 14 and 16.
- One fault, which 1.6 has as well: the search field kept the focus when Back closed the keyboard, and Android 10 and 14 brought the
  keyboard back over the history when a dialog closed. On Android 14 a menu was enough, so after a deletion the keyboard covered "Undo".
  HomeScreen now lets go of the focus together with the keyboard. Android 16 does not bring the keyboard back.
- For the script: uiautomator does not show the keyboard, and a swipe over it types words into the search field. Its file must not be on
  /sdcard while the system's file dialog is open, or the dialog never rests. An app that is installed again right after it was removed
  loses its first screen. `logcat -c` leaves the events alone unless they are named.
- Not verified: instant capture with Shizuku in the release build, keyboards other than Gboard, a real phone.

## Nearclip 1.8: keywords, previews of links and search (2026-12-25, PROTOCOL §15, DESIGN §10.1 to §10.3)

- Core: model/Search (letters, finding, ranking, cleanKeywords), model/LinkPicture and model/Composed. Keywords stand next to folders and pictures of links next to
  titles wherever the engine knew those. The CLI has every command and event of §15. Tests: SearchTest, ItemFeaturesTest, and more in LinkTitlesTest,
  GroupFeaturesTest, BackupTest and HostileTest.
- The picture of a link lies in blobs/<clip id>.link, encrypted like the images. Its size is read from the header of the JPEG and kept in w and h of the clip, on
  this device only. "" as its hash means that somebody looked and the page has none. A picture that could not be loaded leaves the hash open, so a later copy of the
  link tries again. Pictures wait behind everything else a session sends, and are read from the disk when it is their turn.
- Files in blobs without an item are deleted at the start. A crash between writing a picture and writing the history left them there for good.
- NFC takes quadratic time for long runs of combining marks, and so does asking whether a text is NFC. A text of 4 MB of them froze 1.7 for more than a minute, on the UI
  thread, because the rows of the history compare contents (§4.4). String.composed() leaves texts with more than 100 marks in a row as they are. It also shows
  Android's Normalizer only the parts of a text that can need it.
- Search: with 1,000 items, ten of them more than a million characters long, a search takes up to 140 ms on an emulator, away from the UI thread. The first one also
  prepares the texts, which takes 1.5 s there. It was 2.6 s when all of them went through Android's Normalizer.
- The large view and an open search: HomeScreen leaves the screen and comes back. The list waits for the results before it shows anything, or it would lose its place.
- Addresses with letters of other languages: ClipLook.Link keeps the address as it was copied in url, while host and rest are how it shows. Links with another kind of
  host, the QR sheet, the card under a finger, the widget and the search go through Format.legible.
- Results get the room of everything that is none: the cards above the list and the button for sending go while they show. The list and the snackbar end above the
  keyboard. Until 1.7 the last results stayed behind it, and so did "Undo" after a swipe. On a phone on its side the top bar and the filters go too while the keyboard is
  open, because they left nothing for a result.
- When the search field lets go of the focus after the use of a hardware keyboard, Android gives it to what it finds from the top left. On a wide screen that is the field
  again, so the keyboard opened right after Back had closed it (Android 14). SearchField gives it to the first result. A search for something below does not get there,
  because the list begins under the top bar and so above the field.
- The editor for keywords saves at once, on every device. Gboard sends a held Backspace as single presses 51 ms apart, which would empty the field and go on with the
  keywords. So a press counts 150 ms after the last change of the text at the earliest.
- Its field owns its text (TextFieldState). One that reports every change and gets its text back is a frame behind when somebody else empties it: letters typed right
  after a comma met the old text and became keywords of their own, and a field that lost the focus reported its old text once more.
- EditorDialog replaces Material's AlertDialog for both editors. On a phone on its side the keyboard leaves about 170 dp, which its title and paddings filled.
- For tests on the screen: accessibility nodes are remembered, so refresh() before reading where one is. The first Enter in touch mode only ends touch mode, and
  setInTouchMode(false) is not reliable on Android 16. An arrow key does it, while the keyboard app can keep letters, digits and Enter for itself (Gboard in Korean does).
  It also needs its time with them: an Enter can overtake the letter before it. Two series on one emulator at a time end each other. The process ends right after the last
  test of a class, before a changed setting is on the disk, so a test must not pause Nearclip even for a moment. Two phones of one group must not run them at the same time:
  the clips of one take the place of what a test of the other has on the clipboard.
- Verified: :core:test 188/188, :app:testDebugUnitTest 52/52, lint without anything new. Interop 40/40 alone. With 1.7 190/208, where the other 18 ask the 1.7 program
  for something only 1.8 has, and 188/192 with the harness of 1.7, where the other 4 need the build of the tailnet library.
- Verified on AVDs of our own (pixel_4 with android-29, 34 and 36, a tablet with android-34, all google_apis arm64) against a CLI of 1.8 and one of 1.7: all device tests but
  InstantCaptureTest, the screens in English, Korean and German, light and dark, with letters at 200 % and on the side, Android 10 with the colors of Nearclip, an update
  from a 1.7 debug build that keeps history, folder, title and the setting, pictures from GitHub, YouTube, Naver and Android Developers, and typing on Gboard's Korean 2-set
  keyboard: "계좌" is found at every key, and a comma or Enter in the middle of a syllable ends a keyword. With App lock nothing of an open editor shows, and it comes back
  after unlocking. Addresses show their letters in rows, the editor, the QR sheet, the card under a finger and the widget, and the clipboard keeps the codes.
- Not verified: the release build with R8, a real phone, TalkBack by ear, keyboards other than Gboard.

## Nearclip 1.9: Nearby over Bluetooth (2026-12-26, PROTOCOL §16.10, DESIGN §11.12)

- core/nearby is what needs no Android, with NearbyTest. NearbyBridge is to the engine what the bridge of the tailnet is. core/engine/Nearby knows who is close and what fits, and NearbyEngineTest
  lets two engines talk over a link in memory that can lose a value. In the app, runtime/BluetoothRadio has every call of android.bluetooth, and ui/devices/NearbySection the switch.
- BluetoothRadio has one loop, which starts and ends everything. It looks whenever something changes, and every 3 s while Nearclip is open or 30 s otherwise. When Bluetooth goes off or on, everything
  starts again, because Android does not end all of it by itself. That broadcast comes from the app for Bluetooth, so its receiver has to be exported.
- Android does one thing at a time for a connection and drops the next one without a word, so Steps waits for each answer. Three calls and one callback have another form on Android 12 than later.
- Before Android 12 the switch cannot be turned on and its row says so, like App lock without a screen lock. Nothing there may ask whether Bluetooth is on, not even a test: up to Android 11 that takes the
  permission BLUETOOTH, which Nearclip does not have.
- For the battery it looks only while Nearclip is open and a member is missing, for 30 s with all it has and then less. It advertises every 250 ms then, and once a second while Nearclip is open and
  everybody is connected. In the background it advertises once a second while a member is missing, and otherwise not at all, which is less than §16.10 allows.
- When one of two devices loses the network, the other one only notices after 45 s of silence, and until then it turned the calls over Bluetooth away as duplicates. Now such a call makes it ask on the old
  connection (prove), which is over when nobody answers for 5 s. The one that has lost the network has to find the other one for that, so an open Nearclip goes on advertising.
- Two things made a new connection slow. Android takes another address whenever it starts to advertise, and calling the old one takes 12 s, so only a device that was heard in the last two seconds is
  called (whereIs). And Android refuses the sixth search within 30 s, so the one that runs only stops for a call that is really made.
- When two phones call each other, the slower one gives up once the other connection stands. Before, it went on for 12 s while that one was in use.
- Bluetooth has a dial of its own (dialMember). In the race on the networks the first address that takes the connection wins, and somebody else can be there by now: another device after the router was
  restarted, this phone itself, or an app for a VPN that takes every connection. Bluetooth was never tried then. The networks among themselves still have that problem, as before.
- Nobody can pair over it. The engine answers such a hello with bad_request when it comes over the bridge.
- For tests: `pm revoke` ends the app, so NearbySectionTest can only allow the permission, and tools/acceptance/android_ci.sh takes it away before. When the computer is busy, the virtual radio can be too
  slow for Android 16, which then restarts its Bluetooth. Nearclip came back after that. The circle next to "Looking for your devices…" never stands still, and ActivityScenario waits for that when it opens
  the app, so the switch has to be off then.
- Verified with two emulators (Android 14 and 16) and their virtual Bluetooth and Wi-Fi. Without the Wi-Fi they are connected after 4 to 6 s, a text takes 0.25 s, 200,000 bytes take 5 to 15 s on a
  busy Mac, and with the Wi-Fi back the session moves there without a gap. Also either one in the background, the switch, a pause, Bluetooth off and on, Nearclip ended by force, midnight in UTC, clocks on
  two days, a network that comes or goes in the middle of a long text, three minutes of silence, and the calls of Android 12 in a copy of the app that uses them on 14 and 16. The release build with R8,
  used through its screens, connects and shares a text each way. NearbySectionTest passes on Android 8, 10, 11, 13, 14 and 16.
- Verified with the engines of the others: the app on Android 14 against a headless peer in C# with the real BluetoothRadio.cs, and one in Swift with the real Bluetooth.swift. Windows and CoreBluetooth were
  stand-ins, and Bumble, a Bluetooth host in Python, gave them adapters in the virtual radio of the emulator. None of that is in the repository. Whoever calls first, and also without tags: a text takes 0.1 s,
  200,000 bytes 4 to 12 s, and small images, what is too large, a new copy while much waits, the network that comes and goes, and the switch do what they should. When the phone loses the Wi-Fi, both agree on
  Bluetooth after 8 to 24 s. When the computer loses its network it is 14 s with Nearclip open on the phone, and 41 s in the background. The Swift peer had a copy of the engine with the same check as prove.
- :core:test 296/296, :app:testDebugUnitTest 59/59. Interop 46/46 alone, and 336/336 with Swift and C# before prove was added.
- Open: when both call at the same moment, and the other one uses one address for everything, both calls share a link. The phone ends its own, and the other one goes with it. After 8 s they are connected again.
- Not verified: real phones, with their status 133, full lists of advertisers and savings of the makers, Android 12, a real Mac, iPhone or PC, how fast and how far it is on the air, and what it takes from
  the battery.

## Nearclip 1.10: the menu of an item, sending money, Android 17 and what wakes a phone (2026-12-27, PROTOCOL §17.1, DESIGN §12.4, §12.6, §12.7)

- The menu of an item was a dropdown at its row. With "More" opening in place it covered the row and changed its width, so it is a sheet now, on tablets as well. It begins with the item, because it can
  cover the row. menuOf has the order for the sheet and for TalkBack, which gets every entry as an action of the row. A submenu takes the place of the first level, and Back leads back.
- Accounts: BankAccount is the port of spec/kinds.py. Toss has a scheme of its own, so its link goes to its package only. The link of KakaoPay is a page on the web and opens without a package: the app
  takes it, or the browser where somebody has turned that off. Both packages stand in <queries>, or Android says that they are not installed.
- Without ACCESS_LOCAL_NETWORK, seen on the emulator: a TCP connection ends after its time, a UDP packet gives EPERM, and a listener hears nothing. NsdManager opens a dialog of the system instead of
  searching, so nothing may search then. Only the network the phone is on is closed and not what lies behind its router, so dialing goes on with its back-off. The same listener works as soon as it is
  allowed. When it is taken away in the settings, Android ends the app and starts the service again after a second. Five minutes without it take 0.3 s of CPU.
- Asking: after the second no Android answers by itself and at once. That is how rememberNetworkRequest knows that a button has to lead to the settings. Back on the question is no answer. Whoever had
  refused Bluetooth for good in 1.9.1 is asked again, because the update brings a new permission into the group. Whoever had allowed it gets the new one without a question, but only when Nearclip
  asks. So it does that when it opens, and the card waits for the answer.
- What else of Android 17 touches Nearclip: the letters of a password that is typed on a keyboard do not show, which the fields of Compose do not do yet (BackupSheets). Static final fields cannot be
  changed, so StoreScreensTest needs an older emulator.
- The share sheet had no access to an image and showed no preview, on Android 16 either. With clip data it has.
- What wakes a phone: Nearclip holds no wake lock, and its only alarm is for the end of a pause. The others ping every 15 to 20 s, each by its own clock, so three devices woke a sleeping phone 721 times
  per hour. Now the first ping makes the phone ask the others too (askOthers), and it is 242 times. That was the real engine with a timer that stands still, like the one of a phone that sleeps, because
  an emulator never sleeps. With one device it stays at 240, which only another interval in the protocol could change.
- NsdManager asks the network every 20 s as long as something searches. 1.9.1 searched all the time once there was another device. Now it does so in the background only while one is missing.
- The clock behind "2 min ago" (rememberNow) went on behind other apps. Now it stops with the page, and is right again when the page comes back.
- One CLI peer, screen off, no charger, release builds on Android 16, per hour. "Doze" is the deep one, forced. mDNS was blocked in the emulator, so those are attempts:

                                  1.9.1   1.10    1.9.1 doze   1.10 doze   1.9.1 Bluetooth   1.10 Bluetooth
      minutes measured               60     60            30           8                40               40
      CPU, seconds                  4.3    1.7           4.1         1.9               5.1              2.1
      threads woken                3913   2029          3815        1959              4428             2987
      of these the main thread      964      0           961           0               971                0
      packets in / out          481/481 481/243      491/429     482/241           480/480          484/409
      mDNS packets sent             369      6           359           0               366               21
      wake locks, alarms              0      0             0           0                 0                0

- In Korean "More" and the ⋮ buttons have the same name. A test that waits for the sheet has to look for something else in it. A test that answers a question of Android within half a second is taken for
  Android itself (LocalNetworkTest waits a moment).
- Verified: :core:test 299/299, :app:testDebugUnitTest 60/60, lint 0 errors, interop 46/46 alone. All device tests but InstantCaptureTest on Android 8, 16 and 17 (google_apis arm64). An update over 1.9.1
  and a new installation of the R8 build on 16 and 17, with everything used once. The remote connection against a test server without the permission. Two emulators, Android 17 and 16, over their virtual
  Bluetooth: connected 6 to 16 s after the Wi-Fi went, 41 s with the other one in the background, a text and a code each way, and back on the network after 7 to 9 s.
- Not verified: a real phone, Toss and KakaoPay themselves (apps of our own stood in for them), interop with Swift and C# since askOthers, deep Doze with Bluetooth on, TalkBack by ear.
