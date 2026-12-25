# Nearclip for Windows

Native Windows app (WinUI 3 / Windows App SDK, C#), the shared C# protocol engine, its tests and the interop CLI.
Nearclip keeps the clipboard of your own devices in sync over the local network and, with Remote connection on, across
networks through an embedded Tailscale node: no Nearclip server, no Nearclip account (see ../docs/PROTOCOL.md and
../docs/DESIGN.md).

```
windows/
  Nearclip.slnx                     solution (the app builds only for the ARM64 / x64 solution platforms)
  Directory.Build.props, global.json, NuGet.Config
  src/Nearclip.Core/                net10.0, no Windows APIs: crypto, framing, sessions, sync engine, store, pairing URI
  src/Nearclip.Cli/                 net10.0 console peer for tools/interop (PROTOCOL.md §9)
  src/Nearclip.App/                 WinUI 3 app (net10.0-windows10.0.22621.0, unpackaged, self-contained, x64 + ARM64)
  tests/Nearclip.Core.Tests/        xUnit v3: the vectors in spec/ + real loopback scenarios
  native/win-{x64,arm64}/           nctailnet.dll, the embedded Tailscale node (tailnet/build.sh windows; gitignored)
  scripts/vm/                       UI helpers used for screenshots in the Parallels test VM
  NOTES.md                          worklog: decisions, VM workflow, verification history
```

## Build and test on macOS (or Linux / Windows)

Requires the .NET 10 SDK.

```sh
cd windows
dotnet test --project tests/Nearclip.Core.Tests/Nearclip.Core.Tests.csproj   # 477 tests
dotnet run --project tests/Nearclip.Core.Tests                               # the same, where dotnet test is unavailable
dotnet build Nearclip.slnx                                                   # Core + CLI + tests (the app is skipped for Any CPU)
dotnet build src/Nearclip.Cli/Nearclip.Cli.csproj -c Release
```

### Interop CLI

```sh
windows/src/Nearclip.Cli/bin/Release/net10.0/Nearclip.Cli --state /tmp/nc-a --name "MacBook (C#)" [--port 45950]
```

The apphost runs directly (no `dotnet run`); `dotnet windows/src/Nearclip.Cli/bin/Release/net10.0/Nearclip.Cli.dll …` works too.
It speaks PROTOCOL.md §9 exactly: one JSON event per line on stdout, one JSON command per line on stdin, log on
stderr; `--port 0` picks a free port; it never touches a clipboard and does no DNS-SD. `tools/interop/run.py` finds
this path automatically:

```sh
python3 tools/interop/run.py                     # swift, kotlin and dotnet if built
python3 tools/interop/run.py --only swift,dotnet
```

The 1.4 additions (PROTOCOL.md §12) are there too: `clear`, `pin`, `snippet`, `copy_files` (a folder goes as
`<name>.zip`), `accept_batch`, `usage`, `detect`, `send_text` with `html`/`rtf` (the CLI always runs the
sensitive-text detector), the `file_batch` event (the batch is exported to `<state>/batches/<batch>/`) and the new
fields of `clip`, `history` and `members`. Copied files are received automatically, and the repair grace is 0 so
`members` reports `repair` at once. `--platform <name>` sets the platform the peer announces (default `cli`) and
`--app-version <version>` its Nearclip version (default 1.8.0).

For 1.6 (PROTOCOL.md §13) it has `open`, `open_answer`, `open_links`, `battery`, `image_text`, `photo_location`, `check` and
`text_tools`, and reports `open_result`, `open_request`, `peer_status`, `image_text` and `check`. It opens nothing itself: it
answers requests the way `open_answer` says.

For 1.7 (PROTOCOL.md §14) it has the commands and events of §9 for folders, titles of links, rules, files without asking, backups and
`vector`, which runs one case of the files in `spec/`. `--local-time <weekday>,<minute>,<second>` starts its local time there (1 = Monday, minute
of the day), for rules with hours. With `metered` on, every session counts as mobile data.

For 1.8 (PROTOCOL.md §15) it has `keywords` and `link_picture`, reports both, and `vector` also runs the cases for the search, for pictures of pages and for the letters of
addresses.

## Build, run and publish the app (Windows 10 1809+ / Windows 11)

Only the .NET 10 SDK is required — the XAML compiler and the Windows SDK projections come from NuGet
(Microsoft.WindowsAppSDK 2.5.1, Microsoft.Windows.SDK.BuildTools). No Visual Studio workload is needed.
The app also needs `native\win-x64\nctailnet.dll` and `native\win-arm64\nctailnet.dll` (remote connection), built on a Mac
with `tailnet/build.sh windows` (Go + llvm-mingw). The build copies the one for its RID next to Nearclip.exe together
with `tailnet/notices/THIRD_PARTY_NOTICES.txt` (Settings › About › View license texts), and stops with a message when the
DLL is missing. For tests, `-p:NearclipTailnet=false` leaves it out: the app then does not offer Remote connection.

```powershell
cd windows
dotnet build Nearclip.slnx -c Release -p:Platform=ARM64          # everything, ARM64
dotnet build src\Nearclip.App\Nearclip.App.csproj -c Debug -p:Platform=x64
src\Nearclip.App\bin\x64\Debug\net10.0-windows10.0.22621.0\win-x64\Nearclip.exe

dotnet publish src\Nearclip.App\Nearclip.App.csproj -c Release -p:Platform=x64   -o artifacts\app\win-x64
dotnet publish src\Nearclip.App\Nearclip.App.csproj -c Release -p:Platform=ARM64 -o artifacts\app\win-arm64
```

The output folder is self-contained (the .NET runtime and Windows App SDK are inside it), so it can be zipped and run
on a clean PC (about 250–270 MB, 535 files). The executable is `Nearclip.exe`. Nearclip runs once per user and data
directory, from whatever folder: a second launch sends its command line to the running instance (named mutex +
WM_COPYDATA to its hidden window) and exits.

| Argument | Effect |
|---|---|
| `nearclip://pair?…` | pair with the device that showed this QR link (also registered as the `nearclip:` URL handler) |
| `C:\…\<name>.nearclip` | restore this backup (the Microsoft Store edition is registered for the file type) |
| `--share <32 hex digits>` | show what was shared: the content is in `%TEMP%\Nearclip\Share\<digits>\share.json` (`{"text":…}`, `{"image":"<file beside it>"}` or `{"files":["<path>",…]}`), in the Store edition in the package's temporary folder. This is how the share sheet hands it over |
| `--background` | start in the notification area only (used by "Open at login") |
| `--show <surface>` | open a surface: `flyout`, `shortcut`, `queue` (starts or ends pasting in order), `add`, `add:address`, `settings` or `settings:<general, devices, window, privacy, history, about>`, `transfers`, `onboarding:<0, 1, 2>`, and the previews `toast`, `prompt:<name>` and `merge:<name>` (the prompt for merging two groups while a device is away) |
| `--theme <light, dark, system>`, `--lang <en-US, ko-KR, ja-JP, zh-Hans, zh-Hant, es-ES, de-DE, system>` | theme now; language at the next start (`--lang` is applied at startup) |
| `--login <on, off>` | turn Open at login on or off (the Run key; the startup task in the Microsoft Store edition) |
| `--quit` | quit the running instance (sends `bye` and withdraws the DNS-SD advertisement) |
| `--debug-lock [off]`, `--debug-send-to <name or id> <text>`, `--debug-copy-text` | Debug builds only, for the test VM: the locked surfaces without Windows Hello, a text with a delivery receipt to one device, Copy text on the newest image |

Environment: `NEARCLIP_DATA` (data directory, default `%LOCALAPPDATA%\Nearclip`), `NEARCLIP_PORT` (default 45821, any free port
if taken), `NEARCLIP_TAILNET_CONTROL` (a test Tailscale control server; Debug builds also read
`%LOCALAPPDATA%\Nearclip\tailnet-control.txt`), `NEARCLIP_TAILNET_LOG` (the node's log file). Data: `settings.json`,
`state\` (identity, group, members, history with pins and the clear marker, blobs with a clip's HTML and RTF in
`<id>.fmt`, tombstones; the group key is encrypted with DPAPI for the current user), `tailnet\` (the embedded node's keys
and state), `logs\nearclip.log`. Copied files received from another computer are put on the clipboard from
`%TEMP%\Nearclip\Clipboard\<batch>` (Store edition: the package's temporary folder, which File Explorer can read); exports
older than ten minutes are removed when another batch arrives, and older than a day at start. A calendar event goes to the
user's calendar app as an .ics file in `Calendar` next to it, which is removed with the next event and at start.
Received files stay in `state\transfers` (encrypted) until the user saves them, or go to the folder chosen in Settings.

**Windows Firewall.** The first time Nearclip listens, Windows asks whether to allow it. If that prompt is dismissed,
Windows adds block rules and other devices cannot connect to this PC (this PC can still connect out). Onboarding,
Settings › Devices and Add device show the state ("Blocked") and offer **Allow…**, which asks for elevation and
replaces the rules with one inbound allow rule for Nearclip.exe. On a network marked Public (common in VMs), the
allow rule must cover the Public profile; the app's rule covers all profiles.
Remote connection only connects out, so it works without the rule; when a direct path is blocked, Tailscale relays
the traffic instead.

### Microsoft Store edition (MSIX)

The Store edition is the same app packed as MSIX: identity `ivLis-STUDIO.Nearclip` (Store ID 9PNQ3Z9S83QS, package family
`ivLis-STUDIO.Nearclip_hxw094hmzvn72`), manifest `packaging\Package.appxmanifest`, logos `packaging\Images` (made by
`design/make-icons.mjs`). On Windows:

```powershell
cd windows
scripts\package-msix.ps1 -Version 1.1.0                    # artifacts\store\Nearclip-1.1.0.msixbundle (+ one .msix per arch)
scripts\package-msix.ps1 -Version 1.1.0 -TestCertificate   # ...plus test-signed copies and a .cer to sideload on a test PC
```

Upload the unsigned bundle to Partner Center (the Store signs it); bump `Version` in the manifest first for every update.
At run time `Platform\PackageInfo.cs` tells the editions apart by package identity. The packaged app:

* opens at login through the `NearclipStartup` startup task, off until the user turns it on (Windows may also let the
  user turn it off in Settings › Apps › Startup); the GitHub build keeps using the Run key and turns it on at first start;
* gets `nearclip:` links through the manifest's protocol declaration instead of a registry handler;
* adds its inbound firewall rules on install (TCP and UDP, all profiles), so the first-run firewall prompt does not appear;
* is in the share sheet of Windows (10 2004 or later) for texts, links, pictures and files;
* opens backups (`.nearclip`) with a double click;
* keeps its data in the same `%LOCALAPPDATA%\Nearclip` as the GitHub build, so switching editions keeps the pairing.

Unlike the self-contained GitHub build, the Store edition uses the Windows App SDK as a framework package: its manifest
declares a `PackageDependency` on `Microsoft.WindowsAppRuntime.2` (MinVersion 2.5.1.0), which the Store installs with
the app. To sideload a test-signed package, install that Windows App Runtime first (the build leaves its packages in
`work-<version>\appx-<arch>\*\Dependencies`). .NET stays inside the package but is trimmed (`PublishTrimmed`,
`TrimMode=partial`, reflection-based System.Text.Json kept on; the package is packed after Publish), and Windows ML
(ONNX Runtime and DirectML, which come with the Windows App SDK and are unused) is left out. Because trimming turns off
built-in COM interop, the app must not use `dynamic` or COM interop RCWs (the firewall check calls COM through vtables).
Package sizes in bytes (version 1.3.0 manifest, same sources):

| Store edition | arm64 .msix | x64 .msix | .msixbundle |
|---|---|---|---|
| self-contained Windows App SDK (before) | 101,372,916 | 104,918,082 | 206,292,978 |
| framework-dependent Windows App SDK | 71,779,165 | 74,509,132 | 146,290,271 |
| + trimmed .NET | 37,425,007 | 39,097,874 | 76,524,859 |
| + without Windows ML (current) | 20,176,256 | 21,432,103 | 41,610,335 |

The listing (copy, screenshots, art and trailers) is built from `docs/store/microsoft-listing.json` and `promo/store.sh`:
export the listing CSV in Partner Center, run `python3 docs/store/build-listing-csv.py EXPORT.csv`, then use Import listings ›
Upload folder with `promo/out/store/import/nearclip-listing`.

## Architecture

```
            ┌──────────────── Nearclip.App (UI thread) ─────────────────┐
 tray / hotkey / clipboard ──► AppModel (port of apple/Shared/AppModel.swift) ──► views
 (message-only window)           │  ▲ NodeEvent (marshalled to the UI thread)
                                 ▼  │
            ┌──────────── Nearclip.Core.NearclipNode (one serial queue) ───────────┐
            │ store (JSON + blobs) · dialer/back-off · inventory/want · forwarding │
            │ PeerSession × n: framing, handshakes, AES-GCM, chunks, ping/pong      │
            └──────────── IDiscovery (DnsSdDiscovery) · ISecretStore (DPAPI) ──────┘
```

* **Core** mirrors the Swift reference engine (`apple/NearclipKit/Sources/NearclipKit/{Session,Node}.swift`): all state is
  owned by one serial queue; socket reads/writes run on tasks and post back. Crypto uses .NET primitives only
  (ECDiffieHellman P-256 raw agreement, HKDF, AesGcm, HMACSHA256, SHA256).
* **Clipboard** (`Platform/ClipboardService.cs`): AddClipboardFormatListener on a message-only window. Reads text with its
  HTML (`HTML Format`, the fragment) and RTF, images (PNG, else DIB → PNG; JPEG at quality 0.9 when the PNG would exceed
  32 MiB), and files copied in File Explorer (CF_HDROP) as a copied batch (PROTOCOL.md §12.7: up to 20 files and
  200,000,000 bytes, folders zipped first). Writes incoming clips with a private `Nearclip.ClipId` format so they are not
  sent back out: HTML as a CF_HTML envelope next to the text and RTF, a received batch as files (CF_HDROP with Preferred
  DropEffect), and sensitive clips (§12.6) excluded from Windows clipboard history and cloud sync. Never records items carrying
  `ExcludeClipboardContentFromMonitorProcessing`, `CanIncludeInClipboardHistory=0`, `CanUploadToCloudClipboard=0` or
  "Clipboard Viewer Ignore", nor copies from ignored apps (matched by the clipboard owner's executable; defaults:
  1Password, Bitwarden, KeePassXC, KeePass). The same owner gives a copy the name of its app (`Platform/SourceApp.cs`, the file description of the
  program). Codes and sensitive text leave the clipboard after three minutes, unless something was copied since.
* **Pasting in order**: `Nearclip.Core/PasteQueue.cs` is the list as a state machine without any system calls, with tests.
  `Model/PasteInOrder.cs` connects it with Windows. The clipboard only holds a promise of the next item (delayed rendering): Windows sends
  WM_RENDERFORMAT when an app takes it, and at that moment GetAsyncKeyState tells whether Ctrl+V, Shift+Insert or the mouse button was just
  pressed. No keyboard hook is needed. `Views/QueueWindow.xaml` is the card, which never takes the focus (WS_EX_NOACTIVATE).
* **Shortcuts of pinned items** (`Model/ItemShortcuts.cs`, `Platform/HotKeyService.cs`): RegisterHotKey for each one. They stay on this PC and follow
  an edited snippet. Ctrl+V is pressed once the keys of the shortcut are up.
* **App lock** (`Platform/AppLock.cs`): Windows Hello through UserConsentVerifier, with the prompt parented to the app window
  (UserConsentVerifierInterop.RequestVerificationForWindowAsync); without Windows Hello the switch is disabled.
  **Copy text** (`Platform/TextRecognition.cs`): Windows.Media.Ocr in the user's profile languages, images larger than
  OcrEngine.MaxImageDimension scaled down first. **Search in images** (`Model/ImageTextReader.cs`) uses the same
  recognizer on a background thread: one image at a time, newest first, only the 200 newest, and not on battery saver.
  **QR codes** (`Model/QrCodeReader.cs`, ZXing.Net) are looked for in the same way. What they say is stored encrypted on this PC.
  **Drag and drop**: history rows drag out as text (with HTML and RTF), a
  bitmap or files, and text, pictures or files dropped on the history are sent like a copy.
* **Discovery** (`Platform/DnsSdDiscovery.cs`): advertises with DnsServiceRegister (mDNS) and browses with the Windows
  DNS-SD association-endpoint watcher; both work unpackaged. TXT updates are serialized (one register/deregister in
  flight).
* **Tray** (Shell_NotifyIcon, light/dark glyph, pulse on send/receive, dimmed while paused), **flyout** (360 × 520 Mica,
  anchored above the tray, closes on deactivation), **hotkey** (RegisterHotKey, Win+Alt+V by default),
  **toast** (borderless always-on-top Mica window, 2.5 s, 5 s with Undo, hover keeps it, click opens history),
  **Settings** (NavigationView + Windows 11 settings cards), **Add device** (QR with the app glyph and countdown,
  Nearby list, connect by address, paste a link, numeric-comparison dialogs for both roles), **Onboarding**
  (welcome, quick setup: firewall, shortcut, open at login; add devices), **open at login** (HKCU Run).
* **Item menu** (`Views/ClipMenu.cs`): put together when it opens, so a text is only looked through for links, phone numbers,
  addresses and dates (`Nearclip.Core/TextTools.cs`) when someone asks. What the entries do is in
  `Model/AppModel.Actions.cs`, which also remembers what a clip from another device replaced on the clipboard (Undo).
* **History** (`Model/AppModel.History.cs`): filters by device and date, folders of pinned items, and deletions, which are final after five seconds.
  `Views/HistoryWindow*.cs` is its window without any layout: keys, choosing, selecting several items, filters, dialogs, dragging, undo and App lock. There are two
  looks of it, one of them in use (`AppHost.UseLook`). `Views/FlyoutWindow.xaml` is the popup, with days and folders as rows of the list, so that the arrow keys reach
  them. `Views/BarWindow.xaml` is the row of cards along the bottom of the screen: `ClipCardView` for a large card, `ClipRowView` with `IsCard` for one of a single line,
  `FolderPill` for a folder that takes cards. The window is as large as what shows of it and slides up from behind the taskbar. `Views/HistoryDialog.xaml` is what both ask
  for, over the list of the popup or in `Views/DialogWindow.cs` above the row. `Views/ViewerWindow.xaml` shows one item large.
* **Search** (`Nearclip.Core/Search.cs`, `HistorySearch.cs`): the items are ranked in the background, and what came out for one counts until something changes about it.
  Keys that mean an item wait for that. The window listens to the text box inside the AutoSuggestBox, which has a syllable while the input method is still
  putting it together (`Controls/Composition.cs`). **Keywords** are changed in `Views/KeywordEditor.cs`.
* **Copying or pasting** (`AppHost.TakeAsync`): the window that was in front (`Platform/FrontApp.cs`, a WinEvent hook) gets the keys as soon as the key that chose the
  item is up, while the row still says that it is copied. Pasting presses Ctrl+V once the modifiers are up.
* **Previews of links** (`Model/LinkPreviewReader.cs`): two HTTPS requests without cookies when a link is copied here and the setting is on, one for the page and one for
  its picture. Every redirect is checked by the rules of PROTOCOL.md §14.4 and §15.3 before it is followed. `Platform/ImageCodec.cs` makes a small new JPEG of the
  picture with the decoders of Windows.
* **Connection check** (`Model/ConnectionCheck.cs`, `Views/ConnectionCheckDialog.cs`): pause, network, firewall and what the
  engine finds for every device, with a button where one helps.
* **Hide in screen sharing** (`Platform/CaptureGuard.cs`): SetWindowDisplayAffinity on every window of the process. A
  WinEvent hook catches those that open later, menus and tooltips included. Before Windows 10 2004 they show as black areas.
* **Battery and sleep**: `Platform/Power.cs` reads GetSystemPowerStatus every minute and on WM_POWERBROADCAST. Waking up
  also ends a timed pause that is over.
* **Localization**: `Strings/<language>/Resources.resw` in English, Korean, Japanese, Simplified and Traditional Chinese,
  Spanish and German. Korean text uses keep-all line breaking (word joiners between Hangul characters), like the Apple apps.
  Dates and times in snippets and menus follow the regional settings of Windows, whatever language the app is in.
* **Theming**: light, dark and high contrast follow the Windows setting or the app's own choice. Brushes in code come
  from keyed ThemeResource styles (`Controls/Themed.cs`), never from `Application.Current.Resources` directly.

## The app on a hosted runner

The job `windows-ui` of `.github/workflows/validate.yml` builds the x64 Debug app and works it on the desktop of a GitHub
runner (Windows Server 2025): `tools/acceptance/windows_ci.py` starts it with a data folder of its own, pairs it with C# CLI
peers on 127.0.0.1, uses real mouse and keyboard input and the real clipboard, and finds the controls with UI Automation. It
covers pairing and merging, toasts and Undo, pasting in order into Notepad and Edge, shortcuts of pinned items, the history with its menus, keys,
selection, filters, folders and large view, the row of cards along the bottom of the screen with dragging, keywords and the search, previews of links (also from the
internet), copying and pasting with the setting either way, typing Korean with the input method of Windows where it is installed, QR codes, pausing (also from the
notification area), the settings, the connection check, snippets, search in images, hiding from capture and the locked
history, in several languages, light, dark, a contrast theme, 200 % text size and 150 % scaling. The artifact
`Windows-screenshots` has a picture and a list of the controls for every step, and the log of the app. Every step starts with an empty
history, the settings of a new user and the devices as they were right after pairing, whatever became of the step before.

```powershell
pip install comtypes pillow
python tools\acceptance\windows_ci.py --shots C:\shots                      # everything, about 25 minutes
python tools\acceptance\windows_ci.py --shots C:\shots --only pairing,toasts # these steps (most need pairing first)
```

It moves the mouse, writes to the clipboard, closes Notepad and Edge without saving, and changes the resolution, text size, scaling, contrast
theme and the firewall rule of that build, so run it on a machine for tests.

## Testing in a VM (how the screenshots were made)

The app was built and run in a Parallels "Windows 11" ARM64 guest with only the .NET SDK installed; the steps, the
`prlctl` commands and the keyboard-injection approach (`prlctl send-key-event --json`) are in NOTES.md.
Screenshots of every surface in English/Korean × light/dark are in ../docs/screenshots/windows/.

## Known limitations

* The app itself builds and runs only on Windows; the Mac builds and tests Core, CLI and tests.
* Ignoring apps matches the executable name of the clipboard owner; apps that copy through a helper process are not
  matched. Password managers that set the exclusion formats are always skipped.
* The Windows Hello prompt itself is untested (the test VM has no Windows Hello; the locked surfaces were checked with
  `--debug-lock`), and dragging rows in and out of the flyout was not tried with real mouse input: the hosted runner starts the
  app as an administrator, and no drag began there.
* The surfaces new in 1.6 were seen on the hosted runner only, not on a PC (NOTES.md says what that leaves open).
* Remote connection was verified in the ARM64 VM against a throwaway control server (Devices showed the Mac as
  *Connected · Remote*, its clip reached the clipboard). Against the real Tailscale service and on x64 it is untested.
* The unpackaged app has no MSIX/Store identity: no Start-menu tile is created by the build; use the published folder
  (or the Store edition above). The Store package was sideload-tested on ARM64 only; the x64 package is build-verified.
