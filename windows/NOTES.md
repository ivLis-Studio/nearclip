# Nearclip for Windows — worklog

Running notes (decisions, commands, status) so work can resume after a context reset.

## Layout

- `src/Nearclip.Core` (net10.0, no Windows APIs): crypto, framing, sessions, sync engine, store, pairing URI.
  Engine design mirrors the Swift reference (`apple/NearclipKit/Sources/NearclipKit/{Session,Node}.swift`):
  one serial queue (`SerialQueue`) owns all state; socket reads/writes run on tasks and post back.
- `src/Nearclip.Cli` — PROTOCOL §9 peer. `tests/Nearclip.Core.Tests` — xUnit v3 (MTP runner, see global.json).
- `src/Nearclip.App` — WinUI 3 app (built in the Parallels guest only).

## Commands (Mac)

- Tests: `cd windows && dotnet test --project tests/Nearclip.Core.Tests/Nearclip.Core.Tests.csproj`, or
  `dotnet run --project tests/Nearclip.Core.Tests --no-restore` where `dotnet test` is unavailable
- CLI: `dotnet build src/Nearclip.Cli/Nearclip.Cli.csproj -c Release` → `src/Nearclip.Cli/bin/Release/net10.0/Nearclip.Cli`
- Interop: `python3 tools/interop/run.py --only swift,dotnet`

## Status log

- 2026-10-24: Core + CLI + tests written. 24/24 tests pass on macOS (all vectors + 12 loopback scenarios).
  Interop runner swift×dotnet: 9/9 PASS (pair-qr+sync and pair-code both directions, mesh swift→dotnet→swift).
  Kotlin CLI not built yet by the Android worker.

## Decisions / interpretations

- Dialing: all endpoints of a peer are raced in parallel (first TCP connect wins), instead of one endpoint per attempt.
- Redial back-off starts at 20 s (spec: "every 20 s"), doubles to 5 min; first attempt immediately at start/resume.
- Same-client duplicate sessions (tie in §4.4): keep the existing one (same as Swift); duplicate dials to an
  address that already has a live client session are skipped so ties don't arise from this side.
- QR join closed by the inviter right after the hello exchange is reported as `no_ticket` (the inviter silently
  closes on a wrong/used ticket per §5.1, so the joiner can't otherwise tell).
- Sessions of an old group are marked detached on leave/join so a late `bye removed` can't make the device leave twice.
- "Sync images" off: local images are not sent; incoming image clips are skipped (not stored) and not re-requested
  during this run.
- Pause = offline (like Swift): listener + DNS-SD stopped, sessions closed with `bye shutdown`. The app does not
  record clipboard changes while paused.

## WinUI app (src/Nearclip.App) — status 2026-10-24

Builds in the guest with only the .NET 10 SDK (no Visual Studio / Windows SDK install needed): Windows App SDK 2.5.1
NuGet + Microsoft.Windows.SDK.BuildTools. Unpackaged, self-contained, AssemblyName `Nearclip` (exe = Nearclip.exe).
Nearclip.slnx includes the app only for the ARM64/x64 solution platforms (Any CPU on macOS skips it).

### VM workflow (Parallels "Windows 11", ARM64, Korean, dark, user p5e1\namjunseo, IP 10.211.55.6, network Public)

- Guest .NET SDK: C:\dev\dotnet (dotnet-install.ps1, 10.0.402 arm64). Source copy: C:\dev\nearclip\windows.
- Transfer: Mac `python3 -m http.server 8765 --bind 10.211.55.2` in /tmp/nearclip-xfer; zip windows/ + spec/test-vectors.json
  there; guest Invoke-WebRequest + Expand-Archive + robocopy /MIR /XD bin obj.
- Build: `dotnet build src\Nearclip.App\Nearclip.App.csproj -c Debug -r win-arm64 -p:Platform=ARM64` (quit the app first:
  `Nearclip.exe --quit`).
- Guest commands: `prlctl exec 'Windows 11' --current-user powershell -EncodedCommand …` (GUI session); without
  --current-user = SYSTEM (firewall rules).
- Input: SendInput/mouse_event from prlctl exec do NOT reach the desktop. Real keyboard input works with
  `echo '[{"key":115,"event":"press"},…]' | prlctl send-key-event 'Windows 11' --json` (X11-style key codes: Enter 36,
  Esc 9, Tab 23, Win 115, Alt 64, Ctrl 37, V 55, arrows 98/104, Delete 107, digits 10–19, period 60). No mouse.
- App dev hooks (second launch forwards args): `--show flyout|shortcut|add|add:address|settings[:page]|onboarding:N|toast|prompt:Name`,
  `--theme light|dark|system`, `--lang en-US|ko-KR|system` (startup only), `--quit`, `nearclip://pair?…`.
- Screenshots: `prlctl capture 'Windows 11' --file x.png` (2050×1222, 200 %), crop with sips; window rects from
  scripts/vm/ui.ps1 -List (running ui.ps1 steals focus: the flyout closes on deactivation, so capture it first).
- Firewall: first launch prompt dismissed → Windows adds Block rules. Test VM fix (as SYSTEM): delete rules for the exe
  + `netsh advfirewall firewall add rule name="Nearclip (dev build)" dir=in action=allow program=<exe> profile=any protocol=tcp`.
  The app shows Blocked + "Allow…" (elevated netsh) in onboarding/Settings/Add device.
- Tray icon promoted for screenshots: HKCU\Control Panel\NotifyIconSettings\<id>\IsPromoted=1.

### Verified live in the guest (2026-10-24)

- DNS-SD both ways across the Parallels shared network: guest Nearby lists the Mac demo app; Mac `dns-sd -B` sees P5E1.
- QR link pairing with the Swift CLI on the Mac (nearclip:// link → joiner dialogs → paired/peer_up on Swift).
- Mac→Windows text (Get-Clipboard exact, toast), Mac→Windows 1.69 MB PNG (byte-exact sha256 on the guest clipboard),
  Windows→Mac text (Set-Clipboard → Swift clip live) and bitmap (1.23 MB PNG).
- Code pairing: guest as joiner (address 10.211.55.2:45961, SAS shown on both sides, Swift accept) and as inviter
  (Swift pair_code → PairPromptWindow, accept). 3-member mesh with forwarding; catch-up after app restart (live:false,
  clipboard untouched); delete everywhere (Ctrl+Delete) → both Swift peers `deleted`; pin (Ctrl+P), search, ↑↓ Enter.
- Win+Alt+V via real key events opens the centered flyout.

### Fixed during VM testing

- DNS-SD: TXT update before the first registration completed orphaned it (9701) → "P5E1 (1)". Now a serialized state
  machine (one register/deregister in flight), Dispose waits for the deregistration at quit.
- Korean line breaking: Loc.S applies keep-all (U+2060 between Hangul word characters); Loc.Raw for Win32 menu/tooltips.
- Firewall card texts per state; Add-device firewall link wraps; headers aligned; port box wider; Enter submits.
- Pair prompt window: Add gets keyboard focus on activation (was Decline), Esc declines.
- Received images without w/h: size read from the PNG/JPEG header.
- Light theme (lead review): brushes read in code from Application.Current.Resources resolved against the *system*
  theme (dark guest) → washed-out captions/link paths/tiles in light mode. All code-built elements now use keyed
  ThemeResource styles from App.xaml (Controls/Themed.cs); no brush lookups in code remain. Toast/prompt backdrops
  are recreated on theme change.
- A pair_failed arriving after the user cancelled no longer resurfaces as a stale "Couldn't connect"; finished join
  results are dismissed when Add device closes.

### Core change (lead, PROTOCOL §4.3 re-add)

- SessionEstablished no longer answers a tombstoned peer with `bye removed`; welcome is always sent and the removal
  check runs only after merging the peer's welcome (SessionWelcome), like Swift/Kotlin. New loopback test
  ReAddedDevice_IsNotRemovedAgain_ByMemberThatMissedTheReAdd (fails with the old check, passes now). 26/26 on macOS.
- Interop (Swift + Kotlin + C# CLIs, 2026-10-24 05:38): `python3 tools/interop/run.py` → 30/30 PASS incl. 6 re-add permutations.

### Real macOS app ↔ Windows app (2026-10-24, demo instance on port 45900)

- Code pairing guest→Mac app by address 10.211.55.2:45900; same code (083 524) on both; accepted in the Mac app's
  prompt (Computer Use click on 추가); Windows showed "You're connected".
- Mac app pasteboard (demo pasteboard studio.ivlis.nearclip.demo-pasteboard) text → guest Get-Clipboard exact + toast;
  guest Set-Clipboard → Mac app pasteboard exact + its history ("P5E1 · 방금"); 1.69 MB PNG Mac app → guest clipboard
  byte-identical (sha256 aad0354d…e423).

### Gotchas

- Long -EncodedCommand payloads (~>4–5 kB) make `prlctl exec` hang on the host; ship scripts via the HTTP server and start
  long jobs with Win32_Process.Create (processes started from prlctl exec are killed when the client exits).
- Running the test project in the guest triggers a Windows Firewall prompt for Nearclip.Core.Tests.exe (loopback
  listeners); dismissing it adds block rules (removed again; loopback tests pass regardless).
- The guest shows the "Windows 정품 인증" (activate Windows) watermark in the bottom-right corner after a while; some
  late screenshots (flyout paused / published build) have it over the flyout footer. VM licensing, not the app.

### Single instance (changed 2026-10-24 06:15)

- The Windows App SDK AppInstance key of an unpackaged app turned out to be scoped to the exe path: the published
  build and the Debug build ran side by side on the same data directory (second one fell back to a random port and
  its hotkey was taken). Replaced by a named mutex `Local\Nearclip.<user>.<hash(data dir)>` + WM_COPYDATA to the primary's
  hidden window (class NearclipMessageWindow, title = instance key). Verified: published exe launched while the Debug
  build runs → forwarded (Add device opened in the running instance, one process); `--quit` + immediate
  `--relaunch --show settings:devices` → new instance takes over 0.2 s after the old one exits.

### Release builds / publish in the guest (2026-10-24 06:16, from the final source)

- `dotnet build Nearclip.slnx -c Release -p:Platform=ARM64` → Core, Cli, Tests, App: 0 warnings, 0 errors.
- `dotnet build src\Nearclip.App\Nearclip.App.csproj -c Release -p:Platform=x64` → 0/0 (x64 compile verified, not run).
- `dotnet publish … -p:Platform=ARM64|x64 -o C:\dev\nearclip-publish\<rid>` → win-arm64 531 files / 246.4 MB,
  win-x64 535 files / 231.1 MB, Nearclip.exe present. The published ARM64 build ran in the guest (flyout, tray).
- Guest `dotnet test` (ARM64 Windows): 26/26.

### Tray (real keyboard input)

- Win+B focuses the notification area; Shift+F10 on the Nearclip icon opens the native menu (status line, Open,
  Add device…, Pause syncing, Settings…, Quit). Pause from the menu → icon dimmed, flyout InfoBar "Syncing paused"
  with Resume, menu item checked; resume → peers reconnect. Screenshots ko-dark-tray-menu*.png, ko-dark-flyout-paused.png.

## Remote connection (2026-10-24)

- Core: Tailnet.cs (P/Invoke to nctailnet.dll; NEARCLIP_TAILNET_LIB for the macOS test CLI), Dialer.RaceAsync (LAN
  first, tailnet +400 ms, through the bridge proxy or directly when the OS has a tailnet address). Tests 28/28.
- App: AppModel remote members, Settings › General remote card (status + sign in / try again / sign out), route text
  on device rows, suggestion link, About license rows + "View license texts" (THIRD_PARTY_NOTICES.txt next to the exe).
  NetworkChange (debounced) tells the node and redials. Debug-only hook `%LOCALAPPDATA%\Nearclip\tailnet-control.txt`.
- Verified in the guest with tools/acceptance/windows_remote.py (throwaway control server at 10.211.55.2): Settings
  "켜짐 · …", Devices "MacBook Pro · 연결됨 · 원격", `Get-Clipboard` = the peer's clip.
- Release (13:15, from this source): Debug ARM64 0 warnings / 0 errors; publish win-arm64 533 files, win-x64 537 files,
  each with nctailnet.dll and THIRD_PARTY_NOTICES.txt. The zips put everything under `Nearclip/`; .NET Framework's
  ZipFile writes backslash separators, so dist/ gets copies with `/` (rewritten on the Mac, CRCs checked).
- The published exe is a new path, so its first start shows the Windows Defender Firewall prompt (left unanswered in
  the test VM). About › "View license texts" checked with UI Automation: Notepad opened THIRD_PARTY_NOTICES.txt.

## Large-image progress (2026-10-24, PROTOCOL §6.6)

- Core: `incoming` messages, `NodeEvent.TransferChanged` (preparing / receiving / failed), transfers per session set,
  `AnnounceImage` / `CancelImage`, `SendImage(…, id)`; CLI `transfer` / `announced` events, `announce_image` /
  `cancel_image`. Tests 28/28.
- App: ClipboardService announces an image before encoding it; a generation counter drops an encode that a newer copy
  replaced (and cancels its announcement). AppModel shows a transfer still running after 0.3 s. ToastWindow: device
  glyph, "…에서 이미지 받는 중…", ProgressBar with "3.1 / 10.6 MB" (indeterminate with "준비 중…" first) and a thumbnail
  slot; stays up while it runs and turns into "…에서 복사됨" in place ("…에서 받은 이미지 · 기록에 저장됨" with
  auto-copy off); failures get a caution circle and "이미지를 받지 못했습니다 · …에서 다시 복사해 보세요." Clicking it
  during a transfer opens the history and keeps the progress away until the image is in. Sizes in the units of the
  history list and File Explorer (1 MB = 1024 KB), so the toast and the flyout agree.
- Verified in the guest with `tools/acceptance/windows_transfer.py` (Swift peer "Galaxy S25" at `--pace 900000`):
  "준비 중…", cancel → toast gone without a message, 3.0 → 7.0 / 10.1 MB (same size as the flyout row), "Galaxy S25에서
  복사됨" with the thumbnail and a 3200×3200 image on the guest clipboard after 14.4 s, peer killed mid-transfer →
  warning, auto-copy off → "기록에 저장됨". A real click (SendInput) on the toast mid-transfer opened the flyout and the
  toast stayed away until "Galaxy S25에서 복사됨".
- Release (17:20, from this source): Debug ARM64 0 warnings / 0 errors; publish win-arm64 533 files, win-x64 537 files;
  dist zips rewritten with `/` separators (earlier zips in ~/.Trash/nearclip-windows-zips-*).

## x64 build with remote connection on, under emulation (found in the final test, 2026-10-24)

- Symptom (Windows 11 ARM64 VM, x64 build emulated): with remote connection on, Nearclip.exe logged "starting" and
  within 3 s was left with one thread that `Stop-Process -Force` could not end; its main thread was gone, so the
  single-instance mutex was abandoned and the next launch became a second primary (one on 45821, one on a fallback
  port, same state directory). No .NET or WER crash record. Remote connection off: the x64 build ran normally.
- Cause: Go's asynchronous preemption in nctailnet.dll (it suspends threads and rewrites their context) kills an x64
  process emulated on ARM64. The x64 CLI with `--tailnet` behaved the same; with `GODEBUG=asyncpreemptoff=1` both
  ran. Fix: TailnetBridge sets that GODEBUG before the DLL loads, only for an x64 process on an ARM64 machine
  (IsWow64Process2); the arm64 build and real x64 PCs are unchanged. Not verified on a real x64 PC.
- Also found: the CLI had no application manifest, so GetVersionEx reported Windows 8 and the embedded node panicked
  ("incoherent Windows version -- missing/outdated manifest?", tailscale.com/net/tshttpproxy via wingoes) on the
  arm64 CLI with `--tailnet`. The app always had the manifest. Nearclip.Cli now has one (supportedOS Windows 10).
- After the fix, in the VM: x64 build with remote on keeps running (51 threads, advertises on 45821, node state
  written); published arm64 and x64 builds pair through a nearclip:// link and sync text both ways through the
  Windows clipboard; x64 and arm64 CLIs with `--tailnet` reach needsLogin without errors and exit cleanly. The stuck
  processes from before the fix only went away with a VM restart.

## 1.4: PROTOCOL §12 and DESIGN §7 (2026-12-11)

Core (`src/Nearclip.Core`):

- `NearclipNode.History.cs` (new): clear markers (§12.2), pins with last-writer-wins, pending pins and `pin` forwarding
  (§12.4), repair states (§12.8), storage usage and deleting received files (§12.9). `SensitiveText.cs` ports
  `spec/sensitive.py` (§12.6); `CfHtml.cs` reads and writes the CF_HTML envelope (§12.5).
- `NearclipNode.Sync.cs`: refused receipts (§12.3), formats on text clips, sensitive expiry with tombstones, `ageMs`,
  pin state and `clear` in inventories, pinned clips past retention. `NearclipNode.Files.cs`: copied batches (§12.7)
  with the `clip` object recomputed on every (re)offer, the auto-accept rule, whole-batch accept and decline,
  `BatchCompleted` with `apply`; file names in NFC (§6.8, `SafeFileName`).
- `NearclipNode.Options`: `TimeSource` (fake clocks in tests) and `RepairGrace` (30 s; 0 in tests and the CLI).

Decisions / interpretations:

- Clear history also drops unpinned clips of earlier groups on this device (no tombstones for them).
- A refusal is only sent for a clip that would otherwise be accepted (not tombstoned, addressed here, not expired); a
  clip this device already has always gets a positive receipt. Unknown `refused` values are kept, cut to 32 characters.
- Pins from 1.3 (`pinTs` 0) load with `pinTs = 1` (1.4.2, PROTOCOL.md §12.4): they now reach the other devices and still
  lose to any later pin change. Pending pins are persisted (at most 1000, 30 days).
- Tombstones made by a clear are kept as clear tombstones (`ClearTombstones`) and left out of `inv` for `clear1` peers;
  `inv` dels for a pinned clip at or before the marker are ignored (PROTOCOL.md §12.2). Until 1.4.1 a clear on one device
  could delete a clip pinned on another one that the clearing device did not know about.
- Formats live in `blobs/<id>.fmt` (vault JSON) and are loaded with the history; a clip frame that would be too large
  goes without them.
- Copied batches: `batch_queued.ids` lists every transfer (devices × files) and is empty when no device can take the
  batch. The app also honours "apply incoming clips automatically" before putting a received batch on the clipboard, and
  shows no toast for batches.
- Repair: the last session time is also set when a member is learned or paired; `rekey` wins over `mismatch`.
- Sensitive: the masked title ends in the last four digits of the text; searching a masked row matches the masked title.
- App lock: a verification-code toast keeps Copy but hides the digits while locked; "Lock after" counts from the flyout
  being hidden. Korean lock copy is one sentence per platform (DESIGN §7.3, no "(으)로" templates).

Verified (2026-12-11):

- Mac: `dotnet run --project tests/Nearclip.Core.Tests --no-restore` 144/144. `tools/interop/run.py` with swift, kotlin
  and dotnet in every ordered pair: §12 scenarios (clear, pins, refused, rich, sensitive, fileclip, repair) 63/63;
  earlier scenarios (pair, code, clip-receipts, transfer, files, file-recovery, mesh, readd) 60/60.
- VM, ARM64 Debug, Korean UI, against the C# CLI on the Mac: masked card with countdown and masked toast, pinned snippet
  with New snippet and Edit, refused label under a sent item, batch row with Receive/Decline (Receive via UIA), repair
  row in Devices, Settings General/Privacy/History (Storage), Copy text (OCR), locked flyout and toast
  (`--debug-lock`). Live: CF_HTML and RTF both ways (a test CF_HTML must be UTF-8 bytes; .NET Framework WinForms writes
  ANSI), card detection on copy, File Explorer copies sent as a batch (a folder as .zip), batches from the Mac put on
  the clipboard as files from `%TEMP%\Nearclip\Clipboard\<batch>`.
- Not verified: the Windows Hello prompt (no Windows Hello in the VM), drag and drop with real mouse input (prlctl has
  no mouse injection), the x64 build running, English-UI screenshots.

Store package (`scripts/package-msix.ps1`, x64 + arm64, 1.3.0 manifest):

- Framework-dependent Windows App SDK (`WindowsAppSDKSelfContained=false`): the manifest gets
  `<PackageDependency Name="Microsoft.WindowsAppRuntime.2" MinVersion="2.5.1.0" …>`; in the VM it resolved to
  Microsoft.WindowsAppRuntime.2 2.7.2.0 (Arm64), already installed there.
- Trimmed (`PublishTrimmed`, `TrimMode=partial`, `JsonSerializerIsReflectionEnabledByDefault=true`), packed after
  Publish (`PublishAppxPackage`; `GenerateAppxPackageOnBuild` packed the untrimmed build output, same size).
  Warnings: IL2026 for reflection-based System.Text.Json (Core, AppSettings), IL2104 for Microsoft.Windows.SDK.NET and
  WinRT.Runtime. Trimming turns off built-in COM: the old `dynamic` firewall check then failed ("Built-in COM has been
  disabled via a feature switch"), and with `BuiltInComInteropSupport=true` it crashed the app with an access violation
  in the COM binder (ITypeInfo.ReleaseTypeAttr) when Settings › Devices opened. `Platform/Firewall.cs` now calls
  INetFwPolicy2 / INetFwRules / IEnumVARIANT / INetFwRule through their vtables, in both editions.
- Windows ML (onnxruntime.dll, DirectML.dll, Microsoft.Windows.AI.MachineLearning.dll: about 40 MB, unused) is left out
  by the `OmitWindowsMLFromStorePackage` target; the managed Microsoft.ML.OnnxRuntime.dll (238 KB) stays.
- Sizes in bytes (arm64 .msix / x64 .msix / bundle): self-contained 101,372,916 / 104,918,082 / 206,292,978;
  framework-dependent 71,779,165 / 74,509,132 / 146,290,271; + trimmed 37,425,007 / 39,097,874 / 76,524,859;
  + without Windows ML and `dynamic` (final) 20,176,256 / 21,432,103 / 41,610,335.
- Sideloading in the VM: import the build's `test-signed\Nearclip-<version>-test.cer` into LocalMachine\TrustedPeople
  (prlctl exec without --current-user); a package of the same version only installs after Remove-AppxPackage (the
  package data was copied to `C:\dev\backup\pkgdata-*` and back). The packaged app reads and writes the real
  `%LOCALAPPDATA%\Nearclip`; its package folder only holds TempState (clipboard exports) and settings hives.
- Smoke test of the installed final package against the C# CLI on the Mac (port 45960): launched from shell:AppsFolder;
  text both ways; HTML and RTF onto the Windows clipboard; card detected on copy; images both ways; copied files both
  ways (export in the package's TempState\Clipboard); flyout, Settings General/Privacy/History/Devices (firewall
  "Allowed" from the manifest rules), Add device, transfers window and toast.

VM notes:

- Parallels clipboard sharing was off during these tests (`prlctl set 'Windows 11' --shared-clipboard off`) so guest
  copies did not reach the Mac's clipboard, and was turned back on at the end. Early test clips (before it was turned
  off) may have reached the Mac's clipboard.
- `package-msix.ps1` writes the `dotnet publish` output with Out-Host: to log it (trim warnings), run the script in a
  child `powershell -File … *>&1`. Array parameters such as `-Arch x64,arm64` do not survive `-File`; leave the default.
- The guest's original data directory was moved to `%LOCALAPPDATA%\Nearclip-pre14-20261211012828`;
  `%LOCALAPPDATA%\Nearclip` holds test data now. The old 1.0.0.0 Store sideload was replaced by the test-signed 1.3.0.0
  package (its data was copied to `C:\dev\backup` first).

## 1.6: PROTOCOL §5.3 and §13, DESIGN §8 (2026-12-24)

Core (`src/Nearclip.Core`):

- `NearclipNode.Links.cs` (§13.2), `NearclipNode.Status.cs` (battery §13.3, connection check §13.6), `NearclipNode.ImageText.cs`
  (§13.4), `ImageLocation.cs` (§13.5), `TextTools.cs` (§13.7). `tests/…/MergeTests.cs` covers §5.3, `DeviceTests.cs` §13.
- For the app: `CalendarEvent.cs` (.ics files), `RecognizedText.cs` (joins the words Windows recognizes and finds the line a search
  matches), `TextTools.PlaceholderValues` and `MemberRecord.HasOlderAppThan`, all with tests in `AppTextTests.cs`.

App (`src/Nearclip.App`):

- New: `Model/AppModel.Actions.cs`, `Model/ConnectionCheck.cs`, `Model/ImageTextReader.cs`, `Views/ClipMenu.cs`,
  `Views/QrWindow.cs`, `Views/ConnectionCheckDialog.cs`, `Platform/CaptureGuard.cs`, `Platform/Power.cs`.
- The pairing prompt window measures its content instead of having fixed sizes (380 × 392 and 460 × 490). Only the part above
  the buttons scrolls when the screen is too small.

Decisions / interpretations:

- Undo: ClipboardService raises `Changed` for everything new on the clipboard, also for what it skips, and `WriteAsync` notes
  whether it replaced something known (`ReplacedKnownContent`: the sequence number of the last read or write).
- The Undo toast never takes the focus. With the keyboard, Undo is in the history: Ctrl+Z while the search box is empty, or
  the button above the list. Toasts are announced to screen readers.
- Selecting: a click can reach the list as ItemClick, as Tapped or as both; both within 200 ms count once. Space selects while the
  search box is empty, Ctrl+Space starts with the current item, Enter copies together. The bar stays at "0 selected" until Esc.
- Enter presses a button that was reached with Tab. Before, it copied the current item.
- "Copy together" uses CR LF between the texts, as other Windows programs do.
- "The 200 newest" images are the 200 newest in the history, whether they have been read or not. Without a recognizer for the
  user's languages nothing is stored, so that another device can read them.
- Windows returns each Chinese or Japanese character as a word. They are joined without spaces, now in "Copy text" as well.
- The medium date is the long date of the regional settings without its weekday and with a short month.
- "Call with …" shows the number when a text has more than one.
- A paused banner that says when syncing resumes leaves out "until you resume". More than an hour left means the clock was
  set back, and syncing resumes.

Verified on the Mac:

- Unit tests, C# interop scenarios and the type check of the app (see the commands in README.md).
- XAML against the WinUI metadata: elements, properties, enum values, resource keys and strings in all 7 languages.
- The code of the model, the clipboard service, the item menu and the history window, unchanged, with stand-ins for WinUI and
  Win32 and real engines on 127.0.0.1: undo, ways to copy, links, snippets, selecting with keys and clicks, pause, image text,
  connection check.

Seen on Windows Server 2025 (x64 Debug, hosted runner, `tools/acceptance/windows_ci.py`, 2026-12-24). It has Segoe Fluent Icons
and Segoe UI Variable, shows Mica as a plain color, and recognizes English text only. Found and fixed there:

- A MenuFlyout whose `Items` are replaced in `Opening` shows its new entries the second time, but clicks on them do nothing. The
  menu of a row is a new one each time (`List_ContextRequested`).
- `Root_PreviewKeyDown` also gets the keys of an open menu: Esc closed the history and the arrows moved the list. It leaves them
  alone while the focus is in a menu.
- PointerExited does not always come after a click on a button that disappears. The toast stayed for good after Undo, so it asks
  for the position of the pointer when its time is up.
- A click on a toast button also reaches `Root_Tapped` afterwards, when the kind of the toast has changed already: Copy on a code
  opened the history.
- The frame of a borderless window is 16 × 8, mostly invisible. The toast counted 2 for it and cut off the lower edge of its
  buttons.
- A closed InfoBar still takes up its margin. At 360 wide it puts its button below the text.
- The AutoSuggestBox reports a change a moment after the last letter. Enter right after typing copied the item selected before.
- Text size 200 % was drawn into windows of the usual size. They grow with it now, up to 1.5 times (`WindowHelper.Growth`).
- A Mica backdrop fades to the new theme when its window shows: windows flashed white in dark mode. A hidden window gets a new
  backdrop with the theme.
- A contrast theme calls `OnDefaultSystemBackdropConfigurationChanged`, whose base method throws. The toast also stayed white.
- Nothing in the QR window had the focus, so Esc did not close it. Done takes the focus once it is loaded.

Still open, as the runner cannot show it: dropping things on the history (no drag began there with 1.6. With the Microsoft Store
edition of 1.7 one did, see below, so the rights of an administrator are not the reason), Hide in screen sharing in a real call
or recording (screenshots leave the windows and their menus out), battery saver,
a PC with a battery, waking from sleep during a timed pause, no network at all, the .ics file in a calendar app (the file is
right; the runner has no app for it), text recognition in other languages than English, Windows Hello, Mica, 200 % scaling
(the runner offers up to 175 %, 150 % was seen), Windows 10 and ARM64.

## 1.7: DESIGN §9, history, pasting in order and shortcuts in the app (2026-12-25)

New: `Nearclip.Core/PasteQueue.cs` with `PasteQueueTests.cs`, `Model/PasteInOrder.cs`, `Model/AppModel.History.cs`, `Model/ItemShortcuts.cs`,
`Model/LinkTitleReader.cs`, `Model/QrCodeReader.cs` (its base `ImageReader.cs` also reads the text in images), `Platform/CopyList.cs`,
`Platform/QrScanner.cs`, `Platform/SourceApp.cs`, `Views/QueueWindow.xaml`, `Views/ViewerWindow.xaml`, `Views/ShortcutRecorder.cs`,
`Controls/CaptionPanel.cs`, `Controls/PointerDrag.cs`, `Controls/ShortcutInput.cs`.

Decisions / interpretations:

- Pasting in order: while a list is open the clipboard holds a promise of the next item with the formats that keep clipboard managers and the
  Windows clipboard history away. Answering WM_RENDERFORMAT counts in the clipboard sequence number but is not announced as a change, so
  ClipboardService takes over the number each time. A copy that Windows has not announced yet is never overwritten. The promise waits for it.
- The same content copied twice in a row is one item. Done items make room when the list is full (50 items, 256 MB). Sensitive text leaves the
  list when it is over everywhere. As the next item it leaves the clipboard after three minutes, and the list waits for the user. A clipboard that a
  password manager empties lets the list go on.
- A right click only counts as a paste in terminals, and a click on Nearclip's own windows never does.
- A browser reads the clipboard again for the page after it has asked once, and Windows only tells of the first time. So the card ticks a pasted item off at once, but the item
  stays on the clipboard until the next paste is coming: Ctrl goes down again, or stays down although V has been up for 60 ms, or a mouse button is pressed. That is never
  sooner than 120 ms after the last request. If none of it happens the next item follows after half a second. Shift only counts when the last paste was Shift+Insert, so that a capital
  letter does not bring the next item. The end of the list waits in the same way before the clipboard gets back what it held.
- The keys and buttons are looked at every 10 ms. For the next item, paste keys count from the last request for the item before it, because V can go down before the item is there.
- When another program reads every change, requests say nothing about a paste. The paste keys alone tick the item off then, and the next one comes in the same way, but never sooner than
  0.3 s after them. A click that no paste keys follow within 1.5 s may have been a paste with the mouse, and only then the card shows the hint about Skip. All of that ends when an item
  is not read for two seconds.
- At the end the clipboard gets back what it held, if that is in the history. Codes and sensitive text do not come back. Whatever did not come
  from the list stays.
- The place of the card is kept as the distance to the nearest corner, so that it fits any screen. While the history is open in its way the card
  stands beside it. Its rows and the card itself are dragged by looking at the mouse 60 times a second (`Controls/PointerDrag.cs`), because Windows only
  lets the active window keep the mouse and the card never is that.
- The entry in the menu of the tray icon opens a submenu while there is a list. Its first line gives the focus to the card, which is the way to it
  with the keyboard: Enter chooses a row, Delete takes it out, Alt or Ctrl with the arrows moves it, Esc goes back to the app.
- A program with more rights than Nearclip, such as a terminal that runs as an administrator, hides its keys and clicks from Nearclip, and Windows drops keys that Nearclip presses there
  (`Native.HasMoreRights` compares the integrity levels). `GetLastInputInfo` still says when there was any input, but not what. So when that program itself asks for the item, and there was
  input after the item was put there and in the last second, that is a paste. The next item follows after 120 ms, because nothing shows when it is needed. When it cannot be told who asks,
  as with Chromium, or when another program reads every change, the card shows the hint about Skip at once. While such a program is in front the card and its rows cannot be dragged.
- Shortcuts of pinned items: Ctrl+A, C, V, X, Y, Z and Insert and the Alt keys of Windows are refused, although RegisterHotKey would take them. During a list
  the item goes in front and the list goes on. In a program with more rights a toast says that it is copied, for "Paste after choosing" as well.
- Folders are rows of the list, so the arrow keys reach them. Left and Right close and open them, F2 renames, Delete deletes.
- The calendar of the filter shows whole months, and the days without items are off. `CalendarView` leaves out every day beyond its range, so a short history was an empty frame
  with one day in it.
- Deleting several items has no question any more, as it can be undone.
- Every change of the history builds the list anew. It keeps the place, the selection and the focus. The arrow keys tell screen readers the row,
  because the focus stays in the search box. The buttons on a row never take the focus, as they are gone with the next change.
- A device that comes or goes does not build the list anew, only what the rows say about devices changes. An open menu belongs to one of the rows, and
  rebuilding them took long enough to lose a click.
- When Windows ends the session, the app quits as it does from its menu: a deletion that could still be undone becomes final, and the other devices hear of it.
- A window goes to its screen first, and its size is worked out after that. Every screen can have its own scaling, which a window takes over when it arrives.
- The large view shows at most 200,000 characters. It closes when App lock locks.
- What QR codes say is stored by the SHA-256 of the picture, encrypted with DPAPI, and forgotten with the last copy of the picture.
- A link that was copied before keeps its title without another request.
- A `settings.json` that is in use is waited for, one second at most. After that Nearclip does not start, because with the settings of a new user it would delete everything
  older than 30 days. A value that cannot be read, from a later version for example, costs only itself. A start that fails ends the process. Until 1.6 it stayed without
  a window and kept the next start from working.
- The log has no links in it. The messages of `HttpRequestException` and `Process.Start` name the address, so only the kind of error is written.

Verified on the Mac: `PasteQueueTests.cs`, the type check and the XAML check, and the code of the model, the clipboard service, the list, the shortcuts, the
history and the menus, unchanged, with stand-ins for WinUI and Win32 and real engines on 127.0.0.1, the three minutes of §14.8 in real time included.

Seen on Windows Server 2025 (x64 Debug, hosted runner, `tools/acceptance/windows_ci.py`, 2026-12-25): pasting in order into Notepad and Edge with keys and with the
menu, with a password, files, a code and a program that reads every change in between, shortcuts of pinned items, filters, folders, the large view, titles, QR codes,
undo, the end of the session, and all of it in light, dark and contrast colors, Korean, German, 200 % text and 150 % scaling. Everything on the runner runs as an
administrator, so the step `administrator` starts Nearclip at the medium integrity level, beside a Notepad that has more rights. Found and fixed there:

- In a window that is never active a button gets the press and the focus, but no movement of the mouse while it is down. Rows of the card could not be dragged.
- A row of a list that takes the focus brings its window to the front, even when another window of the app is in use. The history came to the front of the large view
  with every copy, and the keys went there.
- At 200 % text the list took so long to build that a click on Resume was lost when a device went offline at that moment.
- Showing `ListViewItem`s again starts at the top. `Refresh` puts the first row that shows back where it was.
- In a contrast theme Windows puts a plate behind every text that has a color of its own, and the plate ends where a text is cut off with "…". On the selected row the rest of a long
  link could not be read. The rows take the colors of the list now (`Themed.FollowRow`), as `ListViewItemPresenter` hands them down.
- While a program with more rights is in front, `GetAsyncKeyState` says that nothing is down: of three presses of V a program without these rights saw none. Every paste brought the
  same item again.
- When Nearclip quits, its windows close in any order, and a closed one has no `AppWindow`. The large view gave the focus back to a history that was closed already.

Still open, as the runner cannot show it: Mica, Windows 10 and ARM64, two screens with different scaling, dragging and pasting with a finger, Office and Phone Link as
programs that read every change, real password managers, Windows Hello, and QR codes on battery saver.

For a later version, as it concerns every engine: when two devices dial each other at the same moment, one of the two connections is dropped (PROTOCOL §4.4). A text sent on
that one comes with the catch-up instead, so it is in the history of the other device, but not on its clipboard, and no toast shows. With the C# engine this happened to
1 of 40 texts sent right at `peer_up` and to none of 40 sent 20 ms or 300 ms later. It is probably, though not proven, why the step `toasts` failed once on the runner.
Proposed for §4.4: "A live clip sent on a session that is closed as a duplicate is sent once more on the session that stays, still `live`. A receiver ignores an id it has."

## 1.7: PROTOCOL §14, and files, rules, backups and the share sheet in the app (2026-12-25)

Core (`src/Nearclip.Core`):

- New: `GroupRules.cs` (names, links, rules, sizes) and `LinkTitles.cs` port `spec/group_rules.py` and `spec/link_titles.py`. `NearclipNode.Folders.cs` has folders and
  titles, `NearclipNode.Rules.cs` what each device gets, `Backup.cs` and `NearclipNode.Backup.cs` backups. `WholeFile.cs` writes files for the user under another
  name first, `WindowsFileName.cs` makes names from other devices valid, `RuleSummary.cs` is the line under a device.
- What a member gets later (catch-up, restored pinned items) waits in `PeerSession.Backlog` and is written while less than 4 MiB are queued. A history with many
  large pictures is never in memory at once, and neither is a backup.
- A file for several devices is stored once and deleted when the last one is done with it. Until 1.6 it stayed in `state\transfers` for good; what is left from then
  goes at the next start.

Decisions / interpretations:

- Rules: of two with the same `ts` the one with the greater `rule_key` wins. By hand means a receipt with one recipient. What a rule, a retention or "Sync images" left out
  is asked for again once that changes.
- Titles: a public name whose DNS answer points into the local network is still asked, because only a server with a valid certificate for that name ever sees the request.
  The host is checked as it is written and as `Uri.IdnHost` gives it: for "192.168.0.１" .NET asks 192.168.0.1.
- A file that was taken already only waits for Wi-Fi because of the limit for mobile data. A cost that Windows does not know (some VPNs) counts as not metered.
- Restored items do not count toward the 1,000 items of the history.
- A picture that is broken is left out of a backup instead of failing it.
- Devices that send nonsense (`HostileTests.cs`): times count from 1 to 2^53 - 1, 20,000 deletions and 1,000 members are kept, eight pictures of a device are put together at a
  time, and a deletion that is forgotten at once is not passed on. A `state.json` that is in use is waited for. When it stays so the node does not start, because a new identity
  would cost the group.
- One `want` names at most 500 clips, because a Mac before 1.7 answers no more of a message.
- Titles in Big5: .NET has no table with the characters of Hong Kong, so those few come out wrong. The other platforms read Big5-HKSCS.
- Names of files: "_" for what Windows does not take and in front of device names, shortened so that the path has at most 259 characters.
- The share sheet starts a process for every share (`Platform/ShareTarget.cs`). A ShareOperation belongs to the thread that asked for it, and ReportCompleted brings back the
  app the content comes from. So that process collects the content into a folder, starts `Nearclip.exe --share <name>`, which finds the running instance, and
  reports when the folder is gone. Files are not copied: the other app keeps them until the window is closed.
- "All my devices" sends a text or picture like a new copy (rules apply), single devices get it by hand with a receipt. Files are ordinary transfers either way.

Verified on the Mac:

- Unit tests (404), C# interop (38/38), with 1.6 (40/40), and the scenarios of §14 with Swift (54/54) and Kotlin (32/32). The tests also pass with CRLF files, as Windows
  checks them out.
- The code of the model, unchanged, with stand-ins for WinUI and Win32 and real engines on 127.0.0.1: received files (names, numbers, a folder that goes and comes back),
  metered connections, the lines of rules, sharing texts, pictures, files and folders to all and to single devices, restoring. The rule editor, the backup dialog and the
  share window in the same way: every step, wrong passwords, closing in the middle, a second dialog, App lock, devices that come and go.
- Pages of 1 MiB made to be slow for the title parser: 21 ms at most, and four times the size takes four times as long.

## The Microsoft Store edition on a hosted runner (2026-12-25)

`tools/acceptance/windows_store_ci.py` installs what `package-msix.ps1 -TestCertificate` wrote, together with the Windows App Runtime, and works it on the desktop: some steps
of `windows_ci.py`, and those for what is different in a package, which are the list of all apps, `nearclip:` links, backups with a double click, the startup task, the
language, files for other apps and the share sheet. On a PC of one's own it would replace the installed Nearclip and its data, so it is for runners only.

- Links and backups go the way that Windows takes them, and arguments for the running app go through `IApplicationActivationManager`.
- The data of a new package is in `%LOCALAPPDATA%\Packages\<family>\LocalCache\Local\Nearclip`. Where `%LOCALAPPDATA%\Nearclip` is there already, the package uses that.
  Files of the test are in the home folder of the user, because the temporary folder is below AppData too.
- `windows/tests/ShareSource` is the other app of a share, which opens the share sheet over its window. It is started with the rights of a normal user, like the apps that
  people share from. The sheet does not answer UI Automation there: reading it takes half a minute and finds nothing. So the script looks for the Nearclip icon in its picture
  and clicks on that.
- When a step fails, the pictures `FAIL-<step>-<seconds before>.jpg` show the last 20 seconds of the screen.
- The update from 1.6 was tried on the Mac with the C# engines of both versions on the same folder: texts, formats, pictures, pinned items, snippets, devices and received
  files are the same, a file that waited for a device still arrives, and pinned items of 1.6 go into folders. The settings of 1.6 keep their one retention for text and images.

Seen on Windows Server 2025 (x64), where the package runs with the rights of an administrator like everything else. Two runs, and every step passed in the second:

- The package starts, pairs, restarts with its history and turns its startup task on and off. Links and backups open in it, its firewall rules count, and the texts of all seven
  languages are there.
- Nearclip is in the share sheet with its name and icon, for a text, a link, a picture and files. All of it arrives, at one device or at all of them, and the picture and the
  files are the same. The other app hears that the share is complete, the process that Windows started for it ends, and nothing is left in `TempState\Share`. When Nearclip is
  off a share starts it, and it stays.
- A picture dragged out of the history arrives in a folder of File Explorer, so other programs find what the package writes to `%TEMP%` for that.
- Found there: in the Store edition up to 1.7.0 "Use Windows setting" for the language does nothing after another language was chosen. For a package `PrimaryLanguageOverride` is
  a setting that Windows keeps, so `Program.ApplyLanguage` has to take it back. It does so since then, and the second run, which had that change, was in English again.
- In the first run the step `codes` did not find the notice "QR code content copied", although the content was on the clipboard. In the second it did. The reason is not known.
- The trimmed Release build without a package passed every step of `windows_ci.py` except `locked`, which needs `--debug-lock` of a Debug build.

Still open in the package: the update of an installed 1.6 (only its data was tried), a real sign-in with the startup task on, the rights of a normal user, the share sheet of
Windows 10, content that only the other app can read, and ARM64, which is built but was not started.

## 1.8: PROTOCOL §15, and keywords, search, previews of links, copying or pasting in the app (2026-12-25)

New: `Search.cs`, `HistorySearch.cs` and `NearclipNode.Keywords.cs` (keywords and pictures of links) in Core. In the app `Views/KeywordEditor.cs`, `Views/ChoicePicture.xaml`,
`Views/SettingsPages.Window.cs`, `Controls/Composition.cs`, `Controls/KeywordPanel.cs`, `Controls/WrapPanel.cs`, `Platform/FrontApp.cs`, and `Model/LinkPreviewReader.cs` in
place of `LinkTitleReader.cs`. The row of cards (DESIGN §10.4) has its own part below.

Decisions / interpretations:

- What is no text in the `words` of a message is left out. "Pinned by the backup" means that the restore pins the item.
- The picture of a link is stored like that of an image, under the id of the clip. Files that belong to no clip are deleted at start, and of the others only the first four bytes
  are read then. A picture that cannot be decrypted counts as missing.
- A link that got its title from 1.7 is opened once more when it is copied again, because nobody knows yet whether the page has a picture. When the network fails, nothing is
  remembered. A picture that cannot be used counts as none.
- Only PNG, JPEG, GIF and WebP reach the decoders of Windows, known by how they begin. A picture from another device is left alone when a side has more than 2560 pixels.
- The AutoSuggestBox tells of a change a moment late. The text box inside it does so at once, and also while an input method is still putting a syllable together. The text is
  taken as it is then. The field for keywords is not emptied before the input method is through, which would write the syllable again. For Japanese and Chinese, Enter and the
  arrows stay with the input method as long as it is at work. A comma there is noticed a moment late: what was typed after it by then stays in the field.
- The search runs in the background. Keys that mean an item (Enter, arrows, Ctrl with a letter or number) wait until it is through and then come in their order. Results are one list
  without days or folders. Their rows name the folder.
- AltGr comes as Ctrl and Alt. In 1.7 it chose items by their number on keyboards that have brackets on AltGr+7 to 0. Enter that is held down does something once.
- What is chosen: the key that did it has to come up before the app in front gets the keys. Held down, it would go on there. When Alt is still down a key without meaning follows, so that no
  menu opens in that app. `FrontApp` remembers the window for a click on the icon, when the taskbar is in front.
- With 8 keywords the field takes no more text but keeps the cursor, so that Backspace and Enter still work.
- With App lock on, an open dialog closes with the history. Until 1.7 it was still there the next time, in front of the lock page.
- A row looks at the first lines of a text only. Until 1.7 a text of 4 MiB was split into all its lines for every row that was built.
- The app hears of its own copy through the event thread of the engine, and a page can be read before that. Whether a link is still wanted is therefore asked of the engine (`Has`).
- A click moves the cursor when the button is pressed, which ends a syllable that is still being put together, and the text has it when the button is let go of. The cross in the search box
  is the exception: it leaves the cursor where it is, and the input method would write its syllable into the empty box. So the cursor goes away for a moment first.
- An address shows its letters (`LinkTitles.Legible`). Until 1.7 a row unescaped all of it, also line breaks and characters that turn the direction of the text around.
- The dialogs of Windows (ContentDialog) take the keys when they have faded in, and until then what stands first in them has the focus. Ctrl+K and a word typed at once pressed the cross
  of the first keyword that way. `HistoryDialog` is a part of the window instead: it is there with the cursor in its field before the key that opened it is through.

Verified on the Mac: unit tests (477), C# interop (40/40), and with 1.7 (190/208: the other 18 need 1.7 to know keywords and pictures, and the 1.7 edition of these scenarios passes with
both), the type check and the XAML check. With stand-ins for WinUI and the web: the line of a row at every width, wrapping, and the reader with redirects, pages of 3 MB, pictures that are
too large, private addresses and a network that fails. With them and real engines, the model of the app: keywords of several copies, the order of results, masked items, edited snippets,
previews, the menu, and everything that 1.7 did. A search through 1,000 items with 20 MB of text: 90 ms in the background for the first letter, 1 to 5 ms for the next ones, and at most
0.5 ms on the UI thread.

Seen on the runner (Windows Server 2025), before there was a row of cards: all but two of the steps passed, among them previews, choosing and all five tours. `keywords` failed because of the focus in
ContentDialog, see above. `korean` failed at its last assertion, which was wrong: ㅈ belongs to the syllable before it until a vowel comes, so the box says 곚 and not 계ㅈ.

## 1.8: the history along the bottom of the screen (DESIGN §10.4) (2026-12-25)

`Views/HistoryWindow*.cs` is what both looks share, taken out of `FlyoutWindow`: opening and closing, App lock, the list, keys, choosing, selecting several items, filters, dialogs and dragging. A look
only says where everything stands, and how it comes and goes. `EmptyHistory`, `LockedView`, `PickBar`, `PickMark`, `DropOverlay`, `ClipButtons`, `HistoryDialog` and `Model/ClipWords.cs` are in both.
New for the row: `BarWindow` (dragging a card is in `BarWindow.Drag.cs`), `BarEdge`, `FolderPill`, `ClipCardView`, `ArrivingCard`, `DialogWindow`, `LookPicture`, `Platform/AppIcons.cs`,
`Controls/UpperLinePanel.cs`, `Controls/FirstThatFits.cs` and `Controls/MarkPanel.cs`. A card of one line is a `ClipRowView`.

Decisions / interpretations:

- The window is as large as what shows of the row. Everything around it belongs to the programs there, so no click has to be let through. What is higher than the row has a window of its own: menus and
  the calendar, the dialogs, the large view, and the QR code, which stands in the middle of the screen as before. The window has no frame, which would show at the sides of the screen, but a shadow
  (`WindowHelper.AddShadow`). An `OverlappedPresenter` without a border still leaves the frame of a dialog, so `WindowHelper.RemoveFrame` takes `WS_CAPTION` off the window.
- It stands on the work area of the screen with the mouse. When the program in front covers all of that screen, the row is at the very bottom.
- The row slides by moving its window once per frame, on a thread in the background: Windows keeps the UI thread busy while something is being dragged, and the row has to step aside just then. It
  comes up from behind the taskbar, once its cards have been drawn. The next way up or down ends the one before (`_way`). All the way down one line of it stays on the screen, so that it still belongs to
  that one and its scaling. With another screen below, where it would show, or with animations off in Windows, it is there at once and does not fade, like the popup.
- On its way out the program in front gets the keys first. The check mark on the card stays until the row is gone.
- A card is dragged with the drag and drop of Windows. The list is not built anew meanwhile, because Windows does not say what became of a card that is gone. The pointer carries the card as one line, which
  hides less of what is below it. When another app takes the card, the window under the pointer gets the keys. When nobody does, the row comes back with them.
- `UpperLinePanel` shares out the upper line: what is going on, then the filters and folders, then the hints about the keys. The scroller with the folders is offered all of the room and not only what it needs
  now, because it would not hear of a new folder otherwise. On a small screen with large text the search field takes at most 30 % of the width.
- A click on a filter or a folder leaves the cursor in the search. What was chosen comes into view, whether with the mouse or with the keys.
- The dialogs stand in the middle of the row and grow upwards from its lower edge, with the row dimmed behind them. A snippet or the name of a folder that is not saved yet is still there when the history opens
  the next time, a shortcut is not. The keywords have the place of the upper line, and the other cards are dimmed.
- A clip only carries the name of its app (§9.6). `AppIcons` looks for a program of that name among those that something was copied from, those with a window and those in `App Paths`. Without one the card
  has no icon.
- `CaptionPanel` leaves out the name of an app or a folder when no more than a letter or two would be left of it. App and time of a large card are in one as well, so a long name does not cut off the time.
- Below a height of 216 the cards become single lines. The edge goes through every height on its way there, so the one from before is put back. The row takes at most three quarters of the screen.
- An image on its way is the header of the list, so it has no number and cannot be selected. There is no toast for it while the row is open. Other toasts and the card for pasting in order stand above the row.
- The large view stands above the row, where ← and → go through the items as well. With less than 300 pixels there it stands over the row.
- The app follows the wheel over the cards (`FollowWheel`). Over the filters and folders that is left to the ScrollViewer.

Verified on the Mac: the type check and the XAML check, unit tests (477), C# interop (40/40), and the model of the app with stand-ins for WinUI and real engines (318 checks). Steps for the runner:
`along_the_bottom`, the row in every tour, and the locked row with cards of both sizes in `locked`.

Seen on the runner in the first run with the row: large and small cards, the editor for keywords, the dialog for a snippet and the locked row, in dark and contrast colors, and large cards with 200 % text in
German. Found there and changed since: the frame, a line behind the filters without any folder, names of apps cut down to a dot, and an explanation in the line for keywords that never showed, because a
panel in a ScrollViewer is as wide as the room and not as what is in it.

`along_the_bottom` ended at its first look at the place of the row. So the sliding, stepping aside for a card, the picture on the pointer, the wheel over the folders and dragging the edge have not been seen
yet. The runner draws no shadow for any window, and it has one screen and no touch, so that and two screens, a taskbar on another edge, fingers, Windows 10 without Mica and ARM64 stay open.

Not explained: within a few minutes 3 of 31 runs of all unit tests on the Mac failed in one test each. Where the reason was seen, a node had not answered the first message of a `ScriptedMember` within 10 s,
in `ReceiveNow_GoesOnOverMobileData_AlsoAfterARestart` and in `ManyLargePictures_AreNeverInMemoryTogether`, which runs alone. It is neither a port that another program has as well nor a busy processor:
both were tried.
