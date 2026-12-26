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
dotnet test --project tests/Nearclip.Core.Tests/Nearclip.Core.Tests.csproj   # 697 tests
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
`members` reports `repair` at once. `--platform <name>` sets the platform the peer announces (default `cli`), `--model <name>`
its model (default `dotnet`; an `ios` peer shows as a tablet with `iPad`) and `--app-version <version>` its Nearclip version (default 1.10.0).

For 1.6 (PROTOCOL.md §13) it has `open`, `open_answer`, `open_links`, `battery`, `image_text`, `photo_location`, `check` and
`text_tools`, and reports `open_result`, `open_request`, `peer_status`, `image_text` and `check`. It opens nothing itself: it
answers requests the way `open_answer` says.

For 1.7 (PROTOCOL.md §14) it has the commands and events of §9 for folders, titles of links, rules, files without asking, backups and
`vector`, which runs one case of the files in `spec/`. `--local-time <weekday>,<minute>,<second>` starts its local time there (1 = Monday, minute
of the day), for rules with hours. With `metered` on, every session counts as mobile data.

For 1.8 (PROTOCOL.md §15) it has `keywords` and `link_picture`, reports both, and `vector` also runs the cases for the search, for pictures of pages and for the letters of
addresses.

For 1.9 (PROTOCOL.md §16) it has `whole_history`, `autofolder`, `autofolders`, `sort_history`, `fill`, `count` and `delete` with `back`. It reports `history_progress`,
`autofolders` and `taken_back`, the members that are `waiting`, and the `link` of a ticket. `vector` also runs the cases of `spec/kinds.json`, `meaning.json` and
`devices.json`. `--retention <text>,<images>` sets the days to keep before anything is dropped at the start.

## Build, run and publish the app (Windows 10 1809+ / Windows 11)

Only the .NET 10 SDK is required — the XAML compiler and the Windows SDK projections come from NuGet
(Microsoft.WindowsAppSDK 2.5.1, Microsoft.Windows.SDK.BuildTools). No Visual Studio workload is needed.
The app also needs `native\win-x64\nctailnet.dll` and `native\win-arm64\nctailnet.dll` (remote connection), built on a Mac
with `tailnet/build.sh windows` (Go + llvm-mingw). The build copies the one for its RID next to Nearclip.exe together
with `tailnet/notices/THIRD_PARTY_NOTICES.txt` (Settings › General › Open-source software), and stops with a message when the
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

`Nearclip.files.txt` in that folder names every file of the version. The build writes it, and an update goes by it: what is not in there belongs to the user and stays.

| Argument | Effect |
|---|---|
| `nearclip://pair?…` | pair with the device that showed this QR link (also registered as the `nearclip:` URL handler) |
| `C:\…\<name>.nearclip` | restore this backup (the Microsoft Store edition is registered for the file type) |
| `--share <32 hex digits>` | show what was shared: the content is in `%TEMP%\Nearclip\Share\<digits>\share.json` (`{"text":…}`, `{"image":"<file beside it>"}` or `{"files":["<path>",…]}`), in the Store edition in the package's temporary folder. This is how the share sheet hands it over |
| `--background` | start in the notification area only (used by "Open at login") |
| `--show <surface>` | open a surface: `flyout`, `shortcut`, `queue` (starts or ends pasting in order), `add`, `add:address`, `settings` (at the page of the last time) or `settings:<devices, window, exchange, keeping, privacy, keys, general>` (`history` and `about` from before 1.10 lead to `keeping` and `general`), `transfers`, `onboarding:<0, 1, 2>`, and the previews `toast`, `prompt:<name>` and `merge:<name>` (the prompt for merging two groups while a device is away) |
| `--theme <light, dark, system>`, `--lang <en-US, ko-KR, ja-JP, zh-Hans, zh-Hant, es-ES, de-DE, system>` | theme now; language at the next start (`--lang` is applied at startup) |
| `--login <on, off>` | turn Open at login on or off (the Run key; the startup task in the Microsoft Store edition) |
| `--replace`, `--updated`, `--update-failed` | the parts of an update (see Architecture), which Nearclip starts itself with |
| `--quit` | quit the running instance (sends `bye` and withdraws the DNS-SD advertisement) |
| `--debug-lock [off]`, `--debug-send-to <name or id> <text>`, `--debug-copy-text` | Debug builds only, for the test VM: the locked surfaces without Windows Hello, a text with a delivery receipt to one device, Copy text on the newest image |

Environment: `NEARCLIP_DATA` (data directory, default `%LOCALAPPDATA%\Nearclip`), `NEARCLIP_PORT` (default 45821, any free port
if taken), `NEARCLIP_TAILNET_CONTROL` (a test Tailscale control server; Debug builds also read
`%LOCALAPPDATA%\Nearclip\tailnet-control.txt`), `NEARCLIP_TAILNET_LOG` (the node's log file), `NEARCLIP_UPDATE_FEED` (takes the
place of GitHub for updates: an https address, or http on this PC; what comes from there is checked in the same way, and Debug
builds take the public key for that from `NEARCLIP_UPDATE_KEY`). Data: `settings.json`,
`state\` (see below), `tailnet\` (the embedded node's keys and state), `logs\nearclip.log`. Copied files received from
another computer are put on the clipboard from
`%TEMP%\Nearclip\Clipboard\<batch>` (Store edition: the package's temporary folder, which File Explorer can read); exports
older than ten minutes are removed when another batch arrives, and older than a day at start. A calendar event goes to the
user's calendar app as an .ics file in `Calendar` next to it, which is removed with the next event and at start.
Received files stay in `state\transfers` (encrypted) until the user saves them, or go to the folder chosen in Settings.

In `state\`, `state.json` has the group, its members, rules, the clear marker and settings of each device. The history is in `history\<n>.json`, up to 64 items or about 64 KB in
each, and the deletions are in `tombstones\<n>.json`, up to 512 in each, so that a change writes only the pieces it is in. `blobs\` has what is not held in memory or
is large: pictures (`<id>.bin`), texts above 32 KB (`<id>.txt`) and the HTML and RTF of a text (`<id>.fmt`). All of them are encrypted. The key for that, the one of the group,
older ones that members which were away can still come with, and the identity of this device are in `secrets\`, encrypted with DPAPI for the current user. A `history.json` of 1.8
or older is read once and deleted when everything in it is in the pieces.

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
scripts\package-msix.ps1 -Version 1.10.0                    # artifacts\store\Nearclip-1.10.0.msixbundle (+ one .msix per arch)
scripts\package-msix.ps1 -Version 1.10.0 -TestCertificate   # ...plus test-signed copies and a .cer to sideload on a test PC
```

Upload the unsigned bundle to Partner Center (the Store signs it); bump `Version` in the manifest first for every update.
At run time `Platform\PackageInfo.cs` tells the editions apart by package identity. The packaged app:

* opens at login through the `NearclipStartup` startup task, off until the user turns it on (Windows may also let the
  user turn it off in Settings › Apps › Startup); the GitHub build keeps using the Run key and turns it on at first start;
* gets `nearclip:` links through the manifest's protocol declaration instead of a registry handler;
* adds its inbound firewall rules on install (TCP and UDP, all profiles), so the first-run firewall prompt does not appear;
* is in the share sheet of Windows (10 2004 or later) for texts, links, pictures and files;
* opens backups (`.nearclip`) with a double click;
* is updated by the Store, and says nothing about updates itself;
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

The texts of the listing are in `docs/store/microsoft-listing.json`, its screenshots, art and trailers are made by `promo/stores.sh`
and `promo/make.sh`. All of it goes to the Store with a release ([docs/RELEASING.md](../docs/RELEASING.md)).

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
  The lines or cells of a text go in with "Split and paste in order" (PROTOCOL.md §16.6).
* **Shortcuts of pinned items** (`Model/ItemShortcuts.cs`, `Platform/HotKeyService.cs`): RegisterHotKey for each one. They stay on this PC and follow
  an edited snippet. Ctrl+V is pressed once the keys of the shortcut are up.
* **App lock** (`Platform/AppLock.cs`): Windows Hello through UserConsentVerifier, with the prompt parented to the app window
  (UserConsentVerifierInterop.RequestVerificationForWindowAsync); without Windows Hello the switch is disabled.
  **Copy text** (`Platform/TextRecognition.cs`): Windows.Media.Ocr in the user's profile languages, images larger than
  OcrEngine.MaxImageDimension scaled down first. **Search in images** (`Model/ImageTextReader.cs`) uses the same
  recognizer on a background thread: one image at a time, newest first, only the 200 newest, and not on battery saver.
  **QR codes** (`Model/QrCodeReader.cs`, ZXing.Net) are looked for in the same way. What they say is stored encrypted on this PC.
  **Drag and drop** (`Views/HistoryWindow.Drag.cs`): rows and cards drag out as text (with HTML and RTF), a
  bitmap or files, or onto a folder, which pins them there. Text, pictures or files dropped on the history are sent like a copy.
* **Discovery** (`Platform/DnsSdDiscovery.cs`): advertises with DnsServiceRegister (mDNS) and browses with the Windows
  DNS-SD association-endpoint watcher; both work unpackaged. TXT updates are serialized (one register/deregister in
  flight).
* **Tray** (Shell_NotifyIcon, light/dark glyph, pulse on send/receive, dimmed while paused), **flyout** (360 × 520,
  anchored above the tray, closes on deactivation), **hotkey** (RegisterHotKey, Win+Alt+V by default),
  **toast** (borderless always-on-top window, 2.5 s, 5 s with Undo, hover keeps it, click opens history),
  **Add device** (QR with the app glyph and countdown,
  Nearby list, connect by address, paste a link, numeric-comparison dialogs for both roles), **Onboarding**
  (welcome, quick setup: firewall, shortcut, open at login; add devices), **open at login** (HKCU Run).
* **Settings** (`Views/SettingsWindow.xaml`, `Views/SettingsPages*.cs`): a NavigationView with the search above the pages, and cards as in the settings of Windows 11.
  `Views/SettingsItems.cs` lists the pages and rows with their names, sentences and other words. The pages take the words of every row from there, and the search
  (`Nearclip.Core/SettingsSearch.cs`, which compares as the one in the history does) goes through the same list. So a new setting is an entry there and a line on its page.
  A result leads to its row (`SettingsWindow.Lead`), and so do links from elsewhere. The window remembers its place, for any screen and scaling (`WindowHelper.PutBack`).
* **Updates** of the edition from GitHub (PROTOCOL.md §17.2): `Model/Updates.cs` looks for a new version and says how far it is, `Views/UpdateCard.cs` and `Controls/NewsDot.cs` show it.
  Without Windows APIs, and with tests: `Nearclip.Core/AppRelease.cs` reads the answer of GitHub and checks signatures, `ReleaseServer.cs` downloads, and `UpdateFolder.cs` unpacks and
  moves files. All of it happens in the folder `Nearclip.update` beside Nearclip.exe, on the same drive. Files in use cannot be replaced, so the new version is unpacked twice: one copy
  (`helper`) is started with `--replace` (`Platform/UpdateHelper.cs`), waits until the app has ended, moves the old files to `old` and the other copy (`new`) into their place, and starts
  Nearclip from there. That one says that it is there. When it does not within a minute, everything goes back and the old version starts, with `--update-failed`. The next start
  deletes the folder, also after a crash.
* **Choosing with the keys held** (`HotKeyService.Hold`, `AppHost.OnHistoryKeys`, `Views/HistoryWindow.Hold.cs`): while the modifier keys of the history shortcut stay down, its letter goes to the
  next item, and letting go chooses. WM_HOTKEY comes each time the letter goes down. The letter with Shift, and Esc, are registered only for that long. Whether the keys are up is seen with
  GetAsyncKeyState every 10 ms, by a thread that ends with it. A keyboard hook would hear of every key in every program.
* **Item menu** (`Views/ClipMenu.cs`): two levels in the order of DESIGN.md §12.4, put together when it opens, so a text is only looked through for links, phone numbers,
  addresses and dates (`Nearclip.Core/TextTools.cs`) when someone asks. What the entries do is in
  `Model/AppModel.Actions.cs`, which also remembers what a clip from another device replaced on the clipboard (Undo).
  Taking back (PROTOCOL.md §16.8) clears the clipboard only while its sequence number is still the one of the copy.
* **History** (`Model/AppModel.History.cs`): filters by device and date, folders of pinned items, and deletions, which are final after five seconds.
  `Views/HistoryWindow*.cs` is its window without any layout: keys, choosing, selecting several items, filters and folders, dialogs, dragging, undo and App lock. There are two
  looks of it, one of them in use (`AppHost.UseLook`). `Views/FlyoutWindow.xaml` is the popup, by day. With the filter Pinned its folders are rows of the list, so that the arrow keys reach
  them. `Views/BarWindow.xaml` is the row of cards along the bottom of the screen: `ClipCardView` for a large card, `ClipRowView` with `IsCard` for one of a single line.
  The window is as large as what shows of it and slides up from behind the taskbar. `FolderPill` is the button of a folder above the items in both looks. `Views/HistoryDialog.xaml` is what both ask
  for, over the list of the popup or in `Views/DialogWindow.cs` above the row. `Views/ViewerWindow.xaml` shows one item large.
  While it stays open (`HistoryWindow.StaysOpen`), what is chosen goes to the window that was in front, which has the keys again right after it.
* **A large history**: `Model/HistoryItems.cs` is the index of the items. It follows the engine clip by clip, and an item never changes, so that a list sees which of its rows are
  other ones now. `Model/HistoryList.cs` makes as many rows as there is room for, 300 more near the end, and changes only those that are different (an observable list of
  groups). A search, a filter and everything else that goes through all items runs in `Model/HistoryFinder.cs` in the background.
* **Folders that fill themselves** (PROTOCOL.md §16.4): the rules on the page about storage in the settings (`Views/SettingsPages.Folders.cs`), their editor (`Views/SortingEditor.cs`). The
  engine applies them. With App lock on, that page counts as the history, and so does the one about shortcuts, which names pinned items.
* **The earlier history** (`Model/AppModel.Earlier.cs`, `Views/EarlierNote.cs`): what a PC that was added without it can get later, and how far that is.
* **See-through windows** (`Controls/ActiveBackdrop.cs`): the history in both looks, the card for pasting in order, the toasts and the large view use DesktopAcrylicController
  with a tint of their own for light and dark. Where Windows cannot do that, with its transparency effects off or in a remote session, they have a solid color.
* **Entering a code** (`AppHost.EnterAsync`): the keys of the number pad with SendInput, 20 ms apart, into the window in front. The clipboard keeps what it has.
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
  Every tree of elements has the language that its Chinese, Japanese and Korean characters take their font from (`Loc.FontLanguage`). New windows get it in `WindowHelper.ApplyTheme`, a
  dialog has to be told. Words that stand out have `Loc.Strong` (`Emphasis.IsStrong` in XAML) in place of semi-bold, which Windows draws too thin in Chinese and Korean.
* **Theming**: light, dark and high contrast follow the Windows setting or the app's own choice. Brushes in code come
  from keyed ThemeResource styles (`Controls/Themed.cs`), never from `Application.Current.Resources` directly.

## The app on a hosted runner

The job `windows-ui` of `.github/workflows/validate.yml` builds the x64 Debug app and works it on the desktop of a GitHub
runner (Windows Server 2025): `tools/acceptance/windows_ci.py` starts it with a data folder of its own, pairs it with C# CLI
peers on 127.0.0.1, uses real mouse and keyboard input and the real clipboard, and finds the controls with UI Automation. It
covers pairing and merging, toasts and Undo, pasting in order into Notepad and Edge, shortcuts of pinned items, the history with clicks, its menus, keys,
selection, filters by kind, device and date, folders and their rules, dragging, and large view, choosing with the keys of the shortcut held, the row of cards along the bottom of the screen, a window that is kept open,
what was copied around an item, splitting a text, entering a code, taking back, keywords and the search, previews of links (also from the
internet), copying and pasting with the setting either way, typing Korean with the input method of Windows where it is installed, QR codes, pausing (also from the
notification area), the settings and their search, updates, the connection check, snippets, search in images, hiding from capture and the locked
history, in several languages, light, dark, a contrast theme, 200 % text size (225 % where there is least room) and 150 % scaling. It gets the earlier history of a device with 9,000 items and prints how long
the history takes to open, to search and to scroll then, takes pictures of the see-through windows over a bright and a dark picture, and looks from which font Chinese, Japanese and Korean come. The artifact
`Windows-screenshots` has a picture and a list of the controls for every step, and the log of the app. Every step starts with an empty
history, the settings of a new user and the devices as they were right after pairing, whatever became of the step before.
No step asks GitHub: the script stands in for it (`Releases`), and for the step `updating` it builds the app a second time with the next version and signs that with a key of its own.

```powershell
pip install comtypes pillow
python tools\acceptance\windows_ci.py --shots C:\shots                      # everything, about 50 minutes
python tools\acceptance\windows_ci.py --shots C:\shots --only pairing,toasts # these steps (most need pairing first)
```

It moves the mouse, writes to the clipboard, closes Notepad and Edge without saving, and changes the resolution, text size, scaling, contrast
theme, transparency effects and the firewall rule of that build, so run it on a machine for tests.

The job `windows-store` of `.github/workflows/release-check.yml` does the same with the Store edition (`tools/acceptance/windows_store_ci.py`): trimmed, installed as a package, and with what only a
package has.

`tools/acceptance/store_screens_windows.py` takes the screenshots `windows/*` of `promo/screens.json` on such a desktop (set `CI=1`), with the devices and items of
`tools/acceptance/store_screens.py`. It uses the display with the largest size there is. A runner's own ends at 1920 × 1080, so for 3840 × 2160 a virtual one has to be installed there first (usbmmidd of
Amyuni, with that size in its list in the registry).

## Testing in a VM

The app was built and run in a Parallels "Windows 11" ARM64 guest with only the .NET SDK installed; the steps, the
`prlctl` commands and the keyboard-injection approach (`prlctl send-key-event --json`) are in NOTES.md.

## Known limitations

* The app itself builds and runs only on Windows; the Mac builds and tests Core, CLI and tests.
* Ignoring apps matches the executable name of the clipboard owner; apps that copy through a helper process are not
  matched. Password managers that set the exclusion formats are always skipped.
* The Windows Hello prompt itself is untested (the test VM has no Windows Hello; the locked surfaces were checked with
  `--debug-lock`), and nothing was dropped on the history from another app with real mouse input.
* What is new since 1.6 was seen on the hosted runner only, not on a PC (NOTES.md says what that leaves open). The runner has no graphics card, so the see-through windows have one solid color there,
  except in the last step, which forces the effects on.
* Remote connection was verified in the ARM64 VM against a throwaway control server (Devices showed the Mac as
  *Connected · Remote*, its clip reached the clipboard). Against the real Tailscale service and on x64 it is untested.
* The unpackaged app has no MSIX/Store identity: no Start-menu tile is created by the build; use the published folder
  (or the Store edition above). The Store package was sideload-tested on ARM64 only; the x64 package is build-verified.
