# Nearclip — Product & UI/UX Design

Nearclip is a universal clipboard for a person's own devices. Copy on one device, paste on any other.
On the **same local network** it needs no server and no account; with **Remote connection** turned on
(§4.7) the devices also find each other across networks through an embedded Tailscale node.
End-to-end encrypted either way.
Wire protocol: [PROTOCOL.md](PROTOCOL.md).

## 1. Principles

1. **Invisible when it works.** On computers, copying is enough — the clip is already on the other
   devices. Phones need one tap at most (OS rules forbid background clipboard reads there).
2. **Honest status.** The user can always see whether sync is on and which devices are reachable
   right now ("Connected" vs "Last seen 3 min ago").
3. **Native everywhere.** macOS = menu bar app + floating panel; Windows = tray app + Windows 11
   flyout; Android = Material 3 (Material You); iOS = SwiftUI following the HIG. Use the platform's
   own controls, fonts, icons (SF Symbols / Segoe Fluent Icons / Material Symbols), sheets and dialogs.
4. **Private by default.** LAN only unless the user turns on Remote connection, always end-to-end
   encrypted, password-manager items are never synced, deleting a clip deletes it on every device.
5. **Calm visuals.** Flat surfaces, system materials (Liquid Glass / vibrancy on Apple, Mica on
   Windows, tonal surfaces on Android). No heavy gradients, no confetti. Motion 150–250 ms,
   ease-out, disabled under Reduce Motion.

## 2. Brand

| Token | Value |
|---|---|
| Name | **Nearclip** |
| Tagline | EN "Copy here. Paste there." · KO "여기서 복사하고, 저기서 붙여넣기." |
| Accent (light) | `#4C5BF5` (Iris) |
| Accent (dark) | `#8B96FF` |
| Online / success | `#2FBF71` |
| Warning | `#F5A524` |
| Destructive | platform red |
| App icon | `design/` (glyph, iOS full-bleed, macOS plate, Android adaptive layers, Windows/ICO) |
| Fonts | system only (SF Pro, Segoe UI Variable, Roboto/Google Sans) with system CJK fallback |

On Android, use Material You dynamic color when available (Android 12+) and the Iris scheme otherwise.
Every platform supports light and dark mode.

Languages: **English and Korean** at launch; every user-facing string lives in the platform's
resource system (String Catalog, `strings.xml`, `.resw`). Device-platform words stay native
("Mac", "Windows PC", "Android", "iPhone").

## 3. Vocabulary (use exactly these terms)

| Concept | English | 한국어 |
|---|---|---|
| The set of paired devices | My devices | 내 기기 |
| Pair a device | Add device | 기기 추가 |
| Unpaired devices on the network | Nearby | 주변 기기 |
| Clipboard history | History | 기록 |
| Pinned clips | Pinned | 고정됨 |
| Device reachable | Connected | 연결됨 |
| Device not reachable | Last seen 5 min ago / Not nearby | 5분 전 연결됨 / 주변에 없음 |
| Global pause | Pause syncing / Syncing paused | 동기화 일시정지 / 동기화 일시정지됨 |
| Receive feedback | Copied from iPhone | iPhone에서 복사됨 |
| Large image on its way | Receiving an image from iPhone… · 3.1 / 8.4 MB | iPhone에서 이미지 받는 중… · 3.1 / 8.4 MB |
| Image that did not arrive | Couldn't receive the image · Copy it again on iPhone. | 이미지를 받지 못했습니다 · iPhone에서 다시 복사해 보세요. |
| Send feedback | Sent to 3 devices | 기기 3대로 보냄 |
| Pairing number | Pairing code | 연결 코드 |
| Cross-network mode | Remote connection | 원격 연결 |
| Route: same network | Connected · Same network | 연결됨 · 같은 네트워크 |
| Route: through the tailnet | Connected · Remote | 연결됨 · 원격 |

## 4. Shared flows

### 4.1 Onboarding (first launch, max 3 steps, skippable after step 1)

1. **Welcome** — app icon, "Copy here. Paste there.", one sentence: "Nearclip keeps the clipboard of
   your devices in sync over your Wi-Fi. Nothing leaves your network." Primary button **Get started**.
2. **Permissions** (only what the platform needs, each with a one-line reason and a live status
   check-mark):
   * macOS: clipboard access → explain the macOS prompt and that "Always Allow" is needed for
     automatic sync (System Settings › Privacy & Security › Paste from Other Apps); local network.
   * Windows: "Allow Nearclip on private networks" when the firewall asks; nothing else.
   * Android: notifications (for the background connection), optional "Don't optimize battery".
   * Android: notification access for **Send verification codes** (on by default, 4.3), with the "Allow restricted
     settings" hint when the switch is greyed out (Android 13+, installed from a file).
   * iOS: local network ("Find devices on your network"); tip about Settings › Nearclip ›
     Paste from Other Apps › Allow for automatic sending.
   * iOS: a page on verification codes with **Show Me How** (the Shortcuts automation, 4.3); iOS has no permission
     to ask for.
3. **Add your devices** — the Add-device UI (4.2) embedded, plus **Done / Skip for now**.

### 4.2 Add device (pairing)

* **Computers** open a dialog/window with two columns:
  * Left: **QR code** (≈ 240 pt, Iris modules on white, rounded quiet zone, app glyph in the center)
    — "Scan with your phone's camera or the Nearclip app." Below: expires-in countdown that refreshes
    the code automatically, and the address line ("192.168.0.12 · port 45821") in secondary text.
  * Right: **Nearby** list (devices on the LAN that are not mine) with platform glyph, name and a
    **Pair** button; empty state "Open Nearclip on your other computer — it will appear here."
    Footer link "Connect by address…" (host:port field).
* **Phones** show a sheet with three entries: **Scan QR code** (primary, camera), **Show my QR code**,
  **Nearby** list. Phones also accept the `nearclip://pair?…` link opened by the system camera.
* **Code confirmation** (numeric comparison) — both sides show the same 6-digit code in large
  monospaced digits, grouped "123 456":
  * Inviter: title "Add ‘Pixel 9’?", body "Make sure ‘Pixel 9’ shows this code.", buttons
    **Decline** / **Add** (default). Appears as a modal dialog (computers: a small always-on-top
    window if the app is in the background; phones: a notification that opens the dialog).
  * Joiner: "Confirm on ‘MacBook Pro’", the code, progress indicator, **Cancel**.
* **Success**: check-mark animation, "‘Pixel 9’ is now one of your devices.", list updates live.
* Errors are human: "That code expired. Show a new one on ‘MacBook Pro’." / "‘MacBook Pro’ declined."
  / "Couldn't reach ‘MacBook Pro’. Make sure both devices are on the same Wi-Fi."

### 4.3 Live sync

* Computer copies → clip is sent silently (the menu-bar/tray icon does a brief 300 ms "send" pulse).
* Computer receives → system clipboard updated, small non-activating toast near the menu bar / tray:
  device glyph, "Copied from iPhone", one-line preview or thumbnail; 2.5 s; hover keeps it;
  click opens the history. Setting to turn the toast off.
* Android receives (connected) → clipboard updated in the background (Android ≥ 13 shows its own
  confirmation; the app adds nothing outside the app). In the app: snackbar.
* iOS receives (app open) → clipboard updated, in-app banner "Copied from MacBook Pro".
* Large images (PROTOCOL.md §6.6): the device that copies one announces it before encoding, so the others can show
  it coming. A transfer still running after 0.3 s shows "Receiving an image from iPhone…" with a progress bar and
  "3.1 / 8.4 MB" (indeterminate with "Preparing…" until the size is known) — in the computer toast (stays up while it
  runs), as a card on top of the history in the phone apps, and as a notification on Android when Nearclip is not
  open. When the image is in, the same surface turns into "Copied from iPhone" with the thumbnail (or "Image from
  iPhone · Saved to history" when auto-copy is off). If it does not arrive: "Couldn't receive the image · Copy it
  again on iPhone." A cancelled announcement just disappears. Clicking the computer toast while it shows progress
  opens the history and keeps the toast away until the image is in.
* Phones send:
  * Android: auto-send when the app opens and the clipboard changed (setting), **Send clipboard**
    FAB, Quick Settings tile, action button on the persistent notification, share sheet target,
    text-selection menu entry "Send to my devices". Optional **Bring copies into Nearclip instantly**
    captures text and links in the background with Shizuku; it is off until the user opts in.
  * iOS: when the app opens and the clipboard changed: auto-send if "Paste from Other Apps" is
    allowed, otherwise a prominent card with the system **Paste** button ("Send what you copied").
    The devices connect a moment later, and the copy still lands on their clipboards (PROTOCOL.md §6.2). The app waits up to
    three seconds for them before it says that the copy is only saved.
* Verification codes (PROTOCOL.md §6.7): a phone sends just the code from a new text message (Android: also
  KakaoTalk) to the other devices, with nothing to confirm on the phone. Android reads the messaging apps'
  notifications ("Send verification codes", on by default; Android 15+ needs the one-time "Let Nearclip see codes"
  step with Shizuku or adb). iOS uses a Shortcuts automation on Message that runs **Send Verification Code**. The
  receiving devices never paste a code on their own; they ask: "A verification code arrived from Junseo's iPhone.
  Copy it?" (ko "준서의 iPhone에서 인증번호가 도착했어요! 복사할까요?") with the code in large digits, **Copy** and
  **Not now** — the computer toast (shown even with arrival notices off; a minute, hover keeps it; clicking it copies),
  the snackbar or a notification with Copy on Android, a banner in the iOS app. A code that comes in through catch-up
  is offered while it is under 3 minutes old.
* Never sync: password-manager items (concealed/transient/sensitive markers), clips larger than the
  limits (show "Too large to sync" in history), anything while **Syncing paused**.
* Loop safety: a clip written by Nearclip is never sent back out as a new clip. Nor is the same content put on the
  clipboard again — by a screenshot tool that sets its picture twice, or by another sync app (Link to Windows / Phone
  Link, Universal Clipboard) that puts back what Nearclip just wrote — or the newest clip copied again within 10 minutes:
  it is on the other devices already. "The same" ignores line endings, Unicode composition and trailing whitespace;
  images compare by their pixels on computers (PNG or bitmap alike) and by their file otherwise. A clip that arrives
  while the clipboard already holds it is not written again and shows no "Copied from …" (computers know what their
  clipboard holds; phones trust what they last wrote or read while the clipboard has not changed since — Android, which
  hides the clipboard in the background, for a minute).

### 4.4 History (main surface on every platform)

* Newest first, grouped **Today / Yesterday / weekday / date**. Pinned clips in their own section at
  the top (or via the Pinned filter on small surfaces).
* The same content copied more than once is one row, its newest copy (pinned when any copy is); pinning or deleting the
  row covers every copy.
* Row: leading = content glyph or image thumbnail (rounded 6–8 pt); title = first 2 lines of text
  (links: domain in bold + path; color codes like `#4C5BF5`: swatch); caption = source device glyph +
  name · relative time; trailing = pin indicator. Clips from this device say "This Mac" / "이 Mac".
* Primary action: **copy** (click/tap/Enter). Confirmation: brief check-mark morph + "Copied".
* Secondary: Pin/Unpin, Delete (from all devices; undo snackbar/toast for 4 s on mobile), Share
  (mobile), Open link (URLs), Save image (mobile), Quick Look / preview (Space on macOS).
* Search field always available (⌘F / Ctrl+F); case-insensitive; matches text and device names.
* Filters as a segmented control / chips: **All · Text · Links · Images · Pinned**.
* Empty state: glyph + "Nothing here yet" + "Copy something on any of your devices."
* Desktop keyboard: ↑/↓ select, Enter copy (and close the panel), ⌘/Ctrl+1…9 quick copy,
  ⌘/Ctrl+P pin, ⌘/Ctrl+⌫/Delete delete, Esc close.

### 4.5 Devices

* "This device" card at top with editable name and platform glyph.
* My devices: glyph, name, platform model text, status dot (green Connected / gray Last seen …).
  Context menu / swipe: **Rename** (own only), **Remove…** (confirm: "Remove ‘Pixel 9’? It will stop
  syncing with your devices.").
* **Add device** button (accent).
* Advanced: "Leave my devices" (this device starts a new, empty group) — confirm dialog.
* A connected device shows its route in its subtitle (§4.7). When Remote connection is off and a
  device is not connected, the list footer offers: "On another network? Turn on Remote connection." /
  "다른 네트워크에 있나요? 원격 연결을 켜 보세요." (opens the setting).

### 4.7 Remote connection (embedded Tailscale)

Off by default. Lives in Settings (macOS/Windows: General page, its own group; phones: its own
section). Copy (EN / KO):

| Element | English | 한국어 |
|---|---|---|
| Group title | Remote connection | 원격 연결 |
| Toggle | Sync across networks | 다른 네트워크에서도 동기화 |
| Explanation (always shown under the toggle) | Keeps your devices connected on different networks — home, office or mobile data. Uses a free Tailscale account; clips stay end-to-end encrypted. | 집, 회사, 모바일 데이터처럼 서로 다른 네트워크에서도 기기끼리 연결됩니다. 무료 Tailscale 계정을 사용하며, 클립은 계속 종단 간 암호화됩니다. |
| starting | Starting… | 준비 중… |
| needsLogin | Sign in to Tailscale to finish turning this on. | Tailscale에 로그인하면 켜집니다. |
| Login button | Sign in with Tailscale | Tailscale로 로그인 |
| Waiting after the button | Waiting for sign-in… | 로그인 기다리는 중… |
| needsApproval | Approve this device in the Tailscale admin console. | Tailscale 관리 콘솔에서 이 기기를 승인하세요. |
| running (title) | On · {account} | 켜짐 · {account} |
| running (detail) | This device: {ip} | 이 기기: {ip} |
| running (hint) | Sign in with the same account on your other devices. | 다른 기기에서도 같은 계정으로 로그인하세요. |
| error | Couldn't start remote connection. {error} | 원격 연결을 시작할 수 없습니다. {error} |
| Retry | Try again | 다시 시도 |
| Sign out | Sign out of Tailscale | Tailscale에서 로그아웃 |

* Turning the toggle on starts the node at once; if it needs a login, the login button is the
  primary action. Login opens Tailscale's sign-in page: macOS/Windows in the default browser, iOS in
  an in-app Safari sheet that closes by itself when the node is running, Android in a Custom Tab.
  The status refreshes live (every 1–2 s until running).
* Turning it off stops the node (the login is kept, so turning it on again is instant). "Sign out of
  Tailscale" also forgets the login.
* Status glyph: globe (SF Symbol `globe`, Segoe `\uE774`, Material `public`), green when running,
  amber for login/approval, red for errors.
* Device rows: "Connected · Same network" / "Connected · Remote" (remote also shows a small globe).
* About: "Direct device-to-device · End-to-end encrypted" / "기기 간 직접 연결 · 종단 간 암호화".

### 4.6 Settings

| Group | Setting | Default |
|---|---|---|
| Sync | Pause syncing | off |
| Sync | Copy incoming clips automatically | on |
| Sync | Sync images | on |
| Desktop | Open at login | on |
| Desktop | Global shortcut for history | macOS ⌃⌘V, Windows Win+Alt+V |
| Desktop | Show a notification when a clip arrives | on |
| Mobile | Send clipboard when Nearclip opens | on |
| Mobile | Copy the newest clip when Nearclip opens (if it arrived ≤ 10 min ago) | on |
| Android | Stay connected in the background (persistent notification) | on |
| Android / Sync | Bring copies into Nearclip instantly (Shizuku on Android 10+) | off |
| Android / Sync | Send verification codes (notification access) | on |
| iOS | Verification codes: Shortcuts automation guide | — |
| Remote connection | Sync across networks (embedded Tailscale, §4.7) | off |
| Privacy | Skip password managers (always on, explained) | — |
| Privacy | Ignore apps… (macOS/Windows list) | 1Password, Bitwarden, KeePassXC, Keychain Access |
| History | Keep history for | 30 days (1 day / 7 days / 30 days / Forever) |
| History | Clear history (on all devices) | — |
| About | version, "Direct device-to-device · End-to-end encrypted", licenses (incl. Tailscale, BSD-3-Clause) | — |

## 5. Platform blueprints

### macOS (Swift, SwiftUI + AppKit, macOS 14+)

* **Menu bar extra** (template glyph). Click → borderless floating **panel** (NSPanel, 380 × ≤ 560 pt,
  system material / Liquid Glass on macOS 26+, 14 pt corner radius) anchored below the icon:
  header (title + connected-device avatars + gear), search field (focused on open), filter control,
  history list, footer status ("Connected to 2 devices" with green dot · Pause).
* **Global shortcut** (⌃⌘V) opens the same panel centered on the active screen (Spotlight-style).
  Enter copies; optional "Paste after choosing" uses Accessibility to send ⌘V to the previous app.
* Receive toast: small capsule window under the menu bar icon (non-activating NSPanel); for a large image a thin
  progress bar with "3.1 / 8.4 MB" and a thumbnail slot, so the capsule keeps its size when it turns into "Copied
  from …". Reduce Motion: a still segment instead of the sweeping one.
* Settings window (SwiftUI `Settings` scene, toolbar tabs General / Devices / Privacy / History /
  About). Add-device window as in 4.2. Onboarding window on first launch.
* No Dock icon (LSUIElement) — the app lives in the menu bar; launch at login via SMAppService.
* Clipboard: poll `NSPasteboard.general.changeCount` (0.4 s). Respect `accessBehavior`
  (macOS 15.4+): when it is `.alwaysDeny`/`.ask`, show a banner in the panel with "Open System Settings".

### Windows (C#, WinUI 3 / Windows App SDK, Windows 10 1809+, best on Windows 11)

* **Tray icon** (light/dark variants). Left click → **flyout window** like Win+V: 360 × 520, Mica
  (Acrylic fallback), 8 px radius, positioned above the taskbar near the tray; closes on deactivate.
  Same content as the macOS panel. Right click → menu (Open, Add device…, Pause syncing, Settings, Quit).
* **Global hotkey** Win+Alt+V (configurable) opens the flyout near the cursor/center.
* Receive toast: small borderless Mica window above the tray, 2.5 s; for a large image a ProgressBar with
  "3.1 / 8.4 MB" and a thumbnail slot, turning into "Copied from …" in place.
* **Settings window**: NavigationView (General, Devices, Privacy, History, About) with Windows 11
  settings-card rows. Add-device dialog as in 4.2. Onboarding window on first launch.
* Clipboard: `AddClipboardFormatListener`; honour the exclusion formats in PROTOCOL.md §8.
* Startup: HKCU `Run` key. Key storage: DPAPI (CurrentUser). Single instance.

### Android (Kotlin, Jetpack Compose, Material 3, minSdk 26)

* Single activity. Top app bar "Nearclip" + device-status chip (avatars + "2 connected").
  Search bar, filter chips, history list with cards; extended FAB **Send clipboard**.
* Bottom sheet / screen for Devices and Add device (Scan QR with CameraX, show my QR, nearby list).
* Foreground service (type `connectedDevice`) while "Stay connected" is on: notification
  "Nearclip · Connected to 2 devices" with **Send clipboard** and **Pause** actions.
* Quick Settings tile "Send clipboard"; share target (text, images); `PROCESS_TEXT` action
  "Send to my devices". Sending from background surfaces uses a transparent, focus-taking activity
  that reads the clipboard, sends, and finishes instantly with a toast.
* Incoming large image while Nearclip is not open: a quiet banner (channel "Incoming images", high importance, no
  sound or vibration) with a progress bar; progress updates don't alert again; it turns into "Copied from …" with the
  thumbnail for 4 s (a second banner), or "Couldn't receive the image". Users can tone the channel down in system
  settings. Not bundled with the persistent notification (no `setSilent`, which groups notifications).
* Optional "Bring copies into Nearclip instantly" ("복사한 항목 바로 Nearclip에 불러오기") in Sync settings.
  Tapping opens a sheet explaining Shizuku, with install → start → allow steps. The main button follows the missing
  step; only granting permission from this flow or explicitly tapping Turn on enables it. On Android ≤9 the sheet
  offers Turn on without Shizuku. Enabling also enables Stay connected. Opting out unregisters the listener.
  The Shizuku clipboard binder calls use the shell identity and adapt to Android API signatures; description
  metadata is checked before reading so own/sensitive copies are skipped. Data flags are checked again after reading.
  Text/links only, no URI/file reads. Pause stops capture. Binder death updates settings and the background
  notification; restarting Shizuku reconnects automatically. The sheet explains the Android Shell paste notice
  and that non-root users must restart Shizuku after reboot. Global clipboard privacy settings are left to Android.
* Edge-to-edge, predictive back, dynamic color, haptics on copy.

### iOS (Swift, SwiftUI, iOS 17+)

* NavigationStack "Nearclip" (large title). Under it: status capsule (avatars + "2 connected").
  Hero card "Send what you copied" with the system **PasteButton** (no permission prompt) when the
  clipboard changed. History list with search (`.searchable`), swipe actions, context menus.
* Toolbar: Devices (sheet), Settings (sheet). Add device sheet with QR scanner (AVFoundation), my QR,
  nearby list; handles `nearclip://pair` links from the Camera app.
* Foreground only networking; when the app becomes active: reconnect, catch up, apply 4.3 rules.
* Haptics: `.success` on pair, light impact on copy.

## 6. Accessibility

VoiceOver / Narrator / TalkBack labels on every control (e.g. "Copy ‘hello world’ from iPhone,
2 minutes ago"), Dynamic Type / text scaling without truncating actions, contrast ≥ 4.5:1, full
keyboard access on computers, Reduce Motion and Reduce Transparency respected.

## 7. Additions in 1.4

Protocol: PROTOCOL.md section 12. These features add **no new notifications**: status appears inline in history, in
the transfer list or in Settings. Use exactly these strings (English · Korean); other languages come later from the
same keys. `{device}` is a device name, `{n}` a count, `{size}` a formatted size, `{min}` minutes.

### 7.1 History

* **Clear history** keeps pinned items. Confirmation: "Clear history on all devices?" · "모든 기기에서 기록을 지울까요?" with
  "Pinned items stay." · "고정한 항목은 남아요." and the button "Clear" · "지우기".
* **Pinned and snippets.** Pins sync to every device. The Pinned filter or section has "New snippet" · "새 문구", which
  opens an editor titled "New snippet" · "새 문구" (placeholder "An address, a reply you send often…" ·
  "주소나 자주 보내는 답장처럼 자주 쓰는 문구", buttons "Save" · "저장" and "Cancel" · "취소"). Snippet rows show a small
  "Snippet" · "문구" tag and offer "Edit" · "편집". Choosing a snippet copies it on this device only, like any history item.
* **Sensitive items** (PROTOCOL 12.6) are masked until revealed: card "Card number •••• {last4}" · "카드 번호 •••• {last4}",
  token "API key or token" · "API 키 또는 토큰", private key "Private key" · "개인 키", rrn "Registration number" ·
  "주민등록번호", unknown "Sensitive info" · "민감한 정보". Under the title: "Deleted in {min} min" · "{min}분 뒤 지워져요"
  (less than a minute: "Deleted in under a minute" · "곧 지워져요"). Actions "Show" · "보기" and "Hide" · "숨기기". No pin action.
  Toasts and notifications use the masked title. Copying a sensitive item works as usual.
* **Refused delivery** under a sent item: "Not received · {device} turned off receiving from this device" ·
  "받지 않음 · {device}에서 이 기기의 항목 받기를 꺼 두었어요", or for `images`: "Not received · Image sync is off on {device}" ·
  "받지 않음 · {device}에서 이미지 동기화가 꺼져 있어요". Other reasons: "Not received by {device}" · "{device}에서 받지 않았어요".
  The existing retry action stays.
* **Copy text** · **텍스트 복사** on image items recognizes text on the device (Vision on Apple, Windows.Media.Ocr on Windows,
  Tesseract on Android) and copies it on this device only. Inline result: "Copied {n} lines" · "{n}줄을 복사했어요"; nothing
  found: "No text found" · "글자를 찾지 못했어요". While working: "Reading text…" · "글자를 읽는 중…".
* **Drag and drop.** Drag any item out of history into another app (text, image or the received file). Dropping text,
  images or files onto the history window or panel sends them like a new copy; files go as a copied batch (PROTOCOL 12.7)
  to computers and as a file transfer to the devices the user picks on phones. Drop overlay: "Drop to send to your devices"
  · "놓으면 내 기기로 보내요".

### 7.2 Devices

* A member with `repair` shows the warning color and "Reconnect needed" · "다시 연결 필요". Detail:
  `rekey` "It was off when the security key changed. Pair it again." · "보안 키가 바뀔 때 꺼져 있었어요. 다시 연결하세요.",
  `mismatch` "It uses a different security key. Pair it again." · "보안 키가 서로 달라요. 다시 연결하세요." Button
  "Pair again" · "다시 연결" opens Add device.

### 7.3 Settings

* "Detect sensitive info" · "민감 정보 감지" (default on): "Card numbers, API keys and private keys you copy are hidden in
  history and deleted from every device after 10 minutes." · "복사한 카드 번호, API 키, 개인 키를 기록에서 가리고 10분 뒤 모든
  기기에서 지워요."
* "App lock" · "앱 잠금" (default off), explained with one full sentence per platform (no "(으)로"-style templates):
  Mac "Ask for Touch ID or your password before showing history." · "기록을 보기 전에 Touch ID 또는 암호로 확인해요.";
  iPhone and iPad "Ask for Face ID or your passcode before showing history." · "기록을 보기 전에 Face ID 또는 암호로
  확인해요." (Touch ID on devices with it); Windows "Ask for Windows Hello before showing history." · "기록을 보기 전에
  Windows Hello로 확인해요."; Android "Ask for your fingerprint, face or screen lock before showing history." · "기록을
  보기 전에 지문, 얼굴 또는 화면 잠금으로 확인해요." "Lock after" · "자동 잠금": "Immediately" · "바로", "1 minute" · "1분 후", "5 minutes" ·
  "5분 후" (default), "15 minutes" · "15분 후", "1 hour" · "1시간 후" of the app being in the background or its window
  closed. Locked surfaces show the app icon, "Nearclip is locked" · "Nearclip이 잠겨 있어요" and "Unlock" · "잠금 해제".
  While locked, toasts and notifications hide clip contents ("New item from {device}" · "{device}에서 새 항목"). Without
  biometrics or a passcode set up, the switch is disabled with "Set up Face ID or a passcode first." · "먼저 Face ID나
  암호를 설정하세요." (Mac "Set up Touch ID or a password first." · "먼저 Touch ID나 암호를 설정하세요.", Windows "Set up
  Windows Hello first." · "먼저 Windows Hello를 설정하세요.", Android "Set up a fingerprint, face or screen lock first." ·
  "먼저 지문, 얼굴 또는 화면 잠금을 설정하세요.").
* Computers: "Send copied files" · "복사한 파일 보내기" (default on): "Files you copy in Finder go to your other computers,
  up to 200 MB at a time. They ask before taking more than 30 MB." · "Finder에서 복사한 파일을 다른 컴퓨터로 보내요. 한 번에
  200MB까지 보내고, 30MB가 넘으면 받는 쪽에서 확인해요." (Windows: "File Explorer" · "파일 탐색기").
* "Receive copied files automatically" · "복사한 파일 자동으로 받기" (computers default on, phones and tablets default off):
  "Files copied on another computer arrive ready to paste, up to 30 MB." · "다른 컴퓨터에서 복사한 파일을 바로 붙여넣을 수 있게
  받아요. 30MB까지예요." (phones and tablets: "Files copied on a computer arrive here automatically, up to 30 MB." · "컴퓨터에서
  복사한 파일을 자동으로 받아요. 30MB까지예요."). When off, batches wait in the transfer list as "{n} files copied on {device} · {size}" ·
  "{device}에서 복사한 파일 {n}개 · {size}" with "Receive" · "받기" and "Decline" · "거절".
* "Storage" · "저장 공간": "Received files" · "받은 파일" "{n} files · {size}" · "{n}개 · {size}", "Images in history" ·
  "기록 속 이미지" "{n} · {size}" · "{n}개 · {size}", and "Delete received files…" · "받은 파일 모두 삭제…" with confirmation
  "Delete all received files from this device? Other devices keep theirs." · "이 기기에서 받은 파일을 모두 지울까요? 다른 기기에는
  남아 있어요." and "Delete" · "삭제".

### 7.4 Quick access

* iOS: a widget "Recent" · "최근 항목" (small: the newest item, medium: three) that never shows sensitive items or codes and
  is redacted on the lock screen. Tapping an item opens Nearclip and copies it. A Control Center control and an Action
  button action "Send clipboard" · "클립보드 보내기" open Nearclip, which sends the clipboard. Shortcuts actions: "Send
  Text to My Devices" · "내 기기로 텍스트 보내기" (text parameter, runs without opening the app), "Get Latest Item" ·
  "최근 항목 가져오기" and the existing "Send Verification Code".
* Android: a home-screen widget "Recent" · "최근 항목" with up to three items (tap copies on this device) and a "Send
  clipboard" · "클립보드 보내기" button, using the same rules.

## 8. Additions in 1.6

Protocol: PROTOCOL.md 5.3 and section 13. **No new notifications**, with one exception that answers something the user just
did: a link sent to an Android phone whose app is in the background needs a tap (8.1). All strings, in every language, are in
`tools/l10n/strings-1.6.json`; the names in `code` below are its ids. `tools/l10n/add_strings.py` writes them into the
catalogs of the four apps.

### 8.1 Item actions

One order everywhere, leaving out what does not apply. Existing actions keep their labels. Since 1.10 they stand on two levels, in the order of 12.4.

1. Copy
2. `copy_plain`: text items that carry HTML or RTF. Computers also: Shift+Enter in the history panel.
3. `copy_clean`: links that `links` (PROTOCOL 13.7) can shorten. Copies the clean link on this device.
4. `copy_as` ▸ HEX, RGB, HSL (values from `colors`, each menu entry shows its value): color items. `rgb()` and `hsl()` texts count
   as colors now and show a swatch like hex codes.
5. Copy text (images) · Show / Hide (sensitive) · Edit (snippets)
6. Up to three of the text's `actions` (PROTOCOL 13.7), for texts that are not a link or color themselves and not masked:
   * phone: `action_call`, opens `tel:` on phones. On computers `action_call_on` for each connected phone with `open1`, which
     sends `tel:` there (13.2). Android opens the dialer without calling. iOS asks by itself.
   * email: `action_email` (`mailto:`), address: `action_maps` (Apple Maps, `geo:` on Android, Google Maps in the browser on
     Windows), url: `action_open`.
   * date: `action_calendar` with the date in the user's format. Opens a prefilled new event (EventKitUI on iOS, the insert
     intent on Android, a temporary .ics file on computers): title = first line of the text (≤ 80 characters), one hour, or
     all day without a time. The user saves it.
7. Open link · `open_on` ▸ connected devices with `open1` to which sending is on (links). The result shows as an inline
   notice in the app: `open_on_done`, `open_on_tap`, `open_on_refused`, `open_on_failed`.
8. `show_qr`: texts and links up to 1,000 bytes that are not sensitive and not codes. Shows the code large on white with
   `qr_hint` and the first line of the text, without the app glyph, error correction M (L above 400 bytes). Closes with
   Esc, a click outside or a swipe. Phones raise the brightness while it is open.
9. Send to device ▸ · Retry · Pin / Unpin · Share · Save image
10. `select`
11. Delete from all devices

**Receiving a link** (8.1.7). Computers open it in the default browser and show the usual small toast with `opened_from` when
arrival toasts are on. Phones open it directly while the app is in front. In the background Android posts one notification
`open_from_title` / `open_from_tap` (channel `open_channel`, removed after 10 minutes) and answers `tap`. iOS is not connected
in the background. With App lock active the link still opens; it shows nothing from the history. Setting `setting_open_links`
with `setting_open_links_info` in the Sync group, default on.

### 8.2 Several items at once

* `select` starts selecting with that item. Computers also: ⌘-click or Ctrl-click toggles, Shift-click extends, and ⌘/Ctrl+A
  inside the list while selecting takes all shown items. Rows show a check mark in place of the shortcut number.
* A bar replaces the footer (phones: the top bar): `selected_count`, `copy_together`, Delete, Cancel. Esc cancels.
* `copy_together` joins the texts **in the order they were selected**, one line break between them, writes the result to this
  device's clipboard and adds it to the history as a new copy, so the other devices get it too. Notice `copied_together`. Images
  are left out; if any were selected the notice adds `images_left_out`. With only images selected the button is disabled.
* Delete removes them everywhere, pinned items included. Undo is the safeguard (9.9).
* Masked sensitive items and codes cannot be selected.

### 8.3 Putting back what was overwritten

* When a clip from another device replaces this device's clipboard, and what was there is still a clip in the history (copied
  here or applied earlier), the "Copied from …" surface offers `clipboard_undo`: the toast on computers, the banner on iOS, the
  snackbar on Android. The toast stays 5 s instead of 2.5 s when it has the button.
* For two minutes the top of the history also shows `clipboard_replaced` with `clipboard_undo`.
* It copies the earlier clip on this device only, with all its formats, and shows `clipboard_restored`. It is not sent again.
* No offer when the earlier content is unknown: password-manager items, ignored apps, files, or anything not in history. The
  same goes for a clipboard that may have changed unseen: on iOS when the pasteboard's change count moved, on Android when the
  app neither has the focus to read the clipboard nor runs instant capture. The offer ends with the next copy.

### 8.4 Pausing for a while

"Pause syncing" gets three choices where it is a menu or a button: `pause_15`, `pause_60`, `pause_indefinitely`. The switch in
Settings stays and means until turned back on. While paused for a time, every place that says "Syncing paused" shows
`paused_until` with the local time. Syncing resumes by itself at that time, also after sleep or a restart that passed it
(checked at launch, on wake and when a phone app opens). Turning it back on early works as before.

### 8.5 Snippets that fill themselves in

The snippet editor has a row `insert_label` with `insert_date`, `insert_time`, `insert_weekday` and `insert_clipboard`. A button
inserts the token (`{date}` …) at the cursor. Rows show tokens as written, in the accent color. Copying the snippet replaces
them (PROTOCOL 13.7): date medium style, time short style, weekday in full, all in the device's locale. Drag and drop, "Send
to device" and "Copy together" use the filled text as well. The stored snippet keeps its tokens.

### 8.6 Search inside images

* History search also matches the recognized text of images (PROTOCOL 13.4). A row found that way shows `found_in_image` with
  the matching line, shortened around the match, in place of its size.
* Computers read new images in the background at low priority, one at a time, newest first, at most the 200 newest, and pause
  on battery saver. Phones read up to the 30 newest without a result, only while the app is in front and not in battery saver.
* `setting_image_search` with `setting_image_search_info` in the History settings, default on. Turning it off stops reading,
  deletes the stored results on this device and ignores results from other devices.

### 8.7 Devices

* A connected device with a battery shows its level at the end of its status line, with a battery glyph: "Connected · Same
  network · 82%". Charging adds a bolt. Accessibility: `battery_a11y` or `battery_charging`.
* **Connection check.** A button `check_title` under the device list, and in the menu of a disconnected device. It opens a sheet
  that says `check_running`, then a list, most urgent first: one line with a symbol (red, amber, green), an explanation and at
  most one button.

| Finding | Shown on | Text · explanation | Button |
|---|---|---|---|
| paused | all | `check_paused` | Resume |
| no network | all | `check_no_network` | `fix_open_settings` (Android, Windows) |
| local network not allowed | Mac, iOS | `check_local_network` | `fix_open_settings` |
| firewall | Windows | `check_firewall` | `fix_allow` |
| background off | Android | `check_background` · `check_background_info` | `fix_turn_on` |
| `pairing` | all | `check_repair` · `check_repair_info` | `fix_pair` |
| `blocked` | all | `check_unreachable` · `check_unreachable_info` | — |
| `missing` | all | `check_not_found` · `check_not_found_info`, with Remote connection off also `check_not_found_remote` | `fix_turn_on` (Remote connection) |
| `waiting` | all | `pair_merge_waiting` | — |
| older version | all | `check_old_version` · `check_old_version_info` | — |
| `connected` | all | name · route | — |

  With nothing to fix the headline is `check_ok`. `check_again` repeats it. The states come from PROTOCOL 13.6.
* **Merging.** The prompt on the device that moves names members that are away: `pair_merge_waiting`, one line under the code.

### 8.8 Privacy

* `setting_hide_capture` with `setting_hide_capture_info`, default off: Nearclip's windows stay out of screen sharing,
  recordings and screenshots (macOS `sharingType = .none` on every window, Windows `WDA_EXCLUDEFROMCAPTURE`, Android
  `FLAG_SECURE`). iOS cannot leave an app out, so while the screen is recorded or mirrored the content is covered with
  `capture_cover`.
* `setting_photo_location` with `setting_photo_location_info`, default on (PROTOCOL 13.5).
* `setting_clean_links` with `setting_clean_links_info`, default off (PROTOCOL 13.7).

Settings groups: Sync gets `setting_open_links`, `setting_photo_location` and `setting_clean_links`. Privacy gets
`setting_hide_capture`. History gets `setting_image_search`.

## 9. Additions in 1.7

Protocol: PROTOCOL.md section 14. **No new notifications.** All strings, in every language, are in `tools/l10n/strings-1.7.json`; the names
in `code` are its ids. Every new control has an accessibility label, works with the keyboard on computers and keeps its place when text is larger.

### 9.1 Paste in order (computers)

For filling in forms: copy several things one after another, then paste them in the same order with the usual keys.

**Starting**

* The shortcut `queue_shortcut` (Mac ⌃⌘C, Windows Win+Alt+C, can be changed or removed in Settings next to the history shortcut, explained by
  `queue_shortcut_info`) opens an empty list. Pressing it again ends it. The menu of the menu bar or tray icon has `queue_title` too.
* In the history, with two or more items selected (8.2), the bar has the button `queue_title` next to `copy_together`. The items are taken in the
  order they were picked, images included. While selecting, rows show the number of the pick instead of a check mark, because the order
  matters for both buttons.

**The card.** A small window that never takes the focus, 300 wide, at the bottom right of the screen with the mouse (Windows: above the tray, toasts
move above it). It can be dragged and remembers its place. It is there for as long as pasting in order is on, so nobody wonders why ⌘V pastes
something else.

* Header: `queue_title`, the counter "2/4", a close button (`queue_end`).
* One row per item: done (check mark, dimmed), next (accent color, bold, `queue_next` at the end), later (plain). Text on one line, images as a
  thumbnail with their size. Sensitive text is masked and everything is masked while App lock is locked. At most 6 rows are visible, the
  list scrolls and keeps the next item in view.
* A click on a row makes it the next one. Rows that are not done can be dragged to another place and have a remove button on hover
  (`queue_remove`).
* Footer: `queue_back`, `queue_skip`, `queue_end`.
* Empty list: `queue_empty` in place of rows and footer.

**What the clipboard holds.** While the list has an item that is not done, the clipboard holds the next item. A copy anywhere on this computer adds to the end of
the list and the clipboard goes back to the next item, so copying and pasting can be mixed. A copy from the history panel adds too. The copies
themselves go to the history and the other devices as usual. The list keeps its own copy of every item, so it also works while syncing is
paused and when an item is deleted from the history. At most 50 items.

* Something that is not added (a password, a file, an app on the ignore list, a verification code the user accepted) stays on the clipboard. The card shows
  `queue_paused` with `queue_continue` and, for files, `queue_not_added`. Continue, or a copy that can be added, puts the next item back.
* Clips from other devices go to the history only and show no toast. Their "Copied from …" would be wrong.
* After the last paste the card shows `queue_done` for 1.5 s and closes. The clipboard gets back what it held when the list was started, when that is known
  (8.3); otherwise the last item stays. The same happens on End, and after 10 minutes without a copy, a paste or a click on the card.
* Sensitive text leaves the list 10 minutes after it was copied, like the history. As the next item it leaves the clipboard after 3 minutes (PROTOCOL 14.8), and
  the card shows `queue_paused`.

**Noticing a paste.** What the user types is never read and no permission is needed. The item is put on the clipboard as a promise (macOS
`NSPasteboardItemDataProvider`, Windows delayed rendering): the system asks Nearclip for the content at the moment an app takes it. It counts as a paste when,
at that moment, the paste keys were just pressed or the mouse was just clicked, and that happened after the item was put there:

| | Keys | Mouse |
|---|---|---|
| macOS | a key was pressed with ⌘ in the last 0.5 s (`NSEvent.modifierFlags` with `CGEventSource.secondsSinceLastEventType` and `counterForEventType`, many times a second while the card is open, because a busy app asks when ⌘ is up again) | the last left click is at most 1 s old |
| Windows | Ctrl and V, or Shift and Insert, are down or went down in the last 0.5 s (`GetAsyncKeyState` 100 times a second while the card is open) | the same with the left button, 1 s |

* After a paste the card ticks the item off at once, but the next one only takes its place on the clipboard when somebody needs it: when the paste modifier (⌘, or Ctrl or Shift)
  goes down again, when it stays down although the letter has been up for 60 ms, or when a mouse button is clicked, never before 120 ms after the last request, and after 500 ms in
  any case. The system reports a format only the first time it is read. Chrome and everything made with it read it again for the same paste, up to 0.3 s later, and would
  find the next item, or nothing at all.
* Some browsers need more time than that: the page of a Chrome that was just starting came 0.6 s after the first request. When the clipboard changes while Chrome or Edge paste, they
  paste nothing at all. So the item stays for 1.5 s in a browser that was started less than a minute ago, or that asked more than 0.1 s after the paste keys (others need 0.02 s; on a Mac
  Chrome asks once its page has seen the key, so that shows a busy page as well). A click, or the modifier going down again, still brings the next item at once. That the modifier has
  not come up yet says nothing then, because people wait for the text. Browsers are the programs that open links and everything made with Electron (macOS: `… Framework.framework` in
  them; Windows: the window class `Chrome_…` or `MozillaWindowClass`, also of the control with the focus). Other programs are through once they have asked.
* After a request that was no paste the item is promised again after 80 ms, or 200 ms when the app takes only some of the formats.
* On a Mac a key is new when its time or the count of pressed keys says so. The times alone miss one now and then: the clock is read a moment before the keys, and a busy Mac takes a break in
  between. After a password field the count has caught up with what was typed there, so there only the time counts.
* Some places hide the keys. In a password field on a Mac (`IsSecureEventInputEnabled`) ⌘ alone counts, or a request later than 0.5 s after the item was put there. A Windows program with
  more rights than Nearclip, such as a terminal that runs as an administrator, hides keys and clicks: its own request counts when there was any input after the item was put there and
  within the last second (`GetLastInputInfo`), and the next item follows 120 ms after the last request. When it cannot be told who asks, or another program reads every change, the card
  shows `queue_reader_hint`.
* A request without keys or click comes from an app that reads every change, such as another clipboard manager. The item is promised again. After two such
  requests in a row that come within 2 s of the promise, the item stays as it is, and the list moves on 0.5 s after the paste keys were pressed, or as soon as another key goes
  down, but never before 0.3 s (on a Mac only when Nearclip may control the computer, 4.6). Where the keys cannot be seen, and for a paste with the mouse, the card shows
  `queue_reader_hint` and moves on with `queue_skip`.
* The promise carries the marks for passing content (macOS `org.nspasteboard.TransientType`, Windows the three formats of PROTOCOL section 8), so that clipboard managers and the
  Windows clipboard history leave it alone, and Nearclip's own mark, so that it is not sent.

The list is a small state machine without any system calls (`PasteQueue` in Swift and C#) with unit tests: add, paste seen, skip, back, jump, move, remove,
foreign copy, continue, end.

### 9.2 Shortcuts for pinned items (computers)

* The menu of a pinned item has `shortcut_set`, or `shortcut_change` and `shortcut_remove`. The dialog `shortcut_title` records the keys (`shortcut_prompt`), explains with
  `shortcut_info_paste` or `shortcut_info_copy` what they do, and shows `shortcut_taken` when the system, another item or Nearclip itself uses them. Keys of other apps are only
  known when the app reserved them for itself. At least one of ⌘ ⌃ ⌥ (Ctrl,
  Alt, Win) is needed. The row shows the keys in place of its number.
* The keys copy the item like choosing it in the history (8.5 fills in snippets) and paste it into the app in front, once all modifier keys are up (at most
  1 s). Where Nearclip cannot paste (App Store edition, or without permission) the toast says `shortcut_copied`. While App lock is locked the keys open
  the history, which asks to unlock.
* Shortcuts belong to this computer and are not synced. They follow an edited snippet (`replaces`, PROTOCOL 14.1), survive as long as the item is
  pinned, and are kept for 7 days when the item disappears, in case its edit has not arrived yet.

### 9.3 Large view

* `view_large` in every item menu, after Copy. Computers: Space on the selected item when the search field is empty, or while the list has the focus.
  Space or Esc closes it, ↑ ↓ show the neighbours, Enter copies. Phones: a full-screen sheet, on Android also from a tap on the thumbnail in the row menu.
* Text can be selected and copied in part. Such a copy is a new copy like any other. Links show the title and the whole address. Below the text:
  `view_text_info`.
* Images fit the window first. Pinch, ⌘/Ctrl with + − 0 or the wheel, and a double click or tap zoom between fitting and 100 % (phones: or twice the
  fitting size where that is more), up to 800 %. 100 % is one pixel per point, two for pictures with 144 dpi such
  as Retina screenshots. Dragging moves the picture.
  Below: size in pixels and bytes.
* The caption shows the device, the app (9.6) and the full date. Sensitive items stay masked until "Show". The view has the buttons Copy and, for images, Copy text and
  what 9.8 finds. App lock and "Hide Nearclip in screen sharing" apply to it.

### 9.4 Filters by device and date

* A button `filter_button` at the end of the search field opens a menu: `filter_device` (`filter_all_devices`, then every device that has items in the history, this device
  first) and `filter_date` (`filter_any_time`, Today, Yesterday, `filter_week`, `filter_day` with a calendar limited to days in the history).
* Active filters stand as chips under the search field, each with a button that removes it, and the button is filled with the accent color. They combine
  with All · Text · Links · Images · Pinned and the search. Without a result: "No matches" with `filter_clear`.
* Closing the history on a computer or leaving the app for 10 minutes on a phone resets them. Search also matches app names, link titles and folder names.

### 9.5 Folders for pinned items

* The Pinned section and the Pinned filter list items without a folder first, then one collapsible group per folder, sorted by name in the user's language, with the
  number of items. New folders are open; each device remembers which ones are closed. A search ignores that and shows every match.
* Item menu of pinned items: `folder_move` ▸ `folder_none` (checked when it applies), the existing folders, `folder_new`. With several items selected the bar's menu has it too, and pins
  what is not pinned yet. A folder's header has a menu with `folder_rename` and `folder_delete` (`folder_delete_info`, no question, with Undo like 9.9).
* The snippet editor has a row `folder_label` with the same choices.

### 9.6 The app something was copied from

* Mac and Windows note the app in front when something is copied (the same check as "Ignore apps"). Rows show it after the device: "MacBook Pro · Safari ·
  3 min ago". When the line is too long, the app name is shortened first. Phones show it for items from computers; iOS and Android do not tell which app copied.
* Setting `setting_source_app` with `setting_source_app_info` in the History group of computers, default on. Turning it off stops noting it; stored names stay.

### 9.7 Titles of links

* A link with a title shows it in bold on the first line, and the domain with the path under it. Copying, sharing and QR codes still use the address.
* `setting_link_titles` with `setting_link_titles_info` in the History group, default off, on every device. Titles that come from other devices
  are shown while it is off, too.

### 9.8 QR codes in images

* Every device looks for QR codes in its image items by itself (Vision, ZXing), in the background like 8.6: on computers the 200 newest, on phones the 30 newest while the app is in front.
  The result is stored with the item on this device only.
* Items with a code have `qr_copy` after "Copy text", which copies the content on this device only (`qr_copied`), and `qr_open` with the host when the content is one http(s) link. Nothing opens
  by itself. With several codes the largest counts.

### 9.9 Taking back a deletion

* Deleting, one item or several, hides the items at once and deletes them everywhere after 5 s. Until then `deleted_one` or `deleted_many` stands with `undo` where the app shows its notices:
  the history panel's footer on computers (⌘Z / Ctrl+Z works too), a banner on iOS, the snackbar on Android. A second deletion commits the first.
* The deletion is also committed when the app quits or, on phones, goes to the background. Closing the panel on a computer does not stop the 5 s.
* "Clear history" keeps its question and has no undo.

### 9.10 How long to keep what

The setting "Keep history for" becomes two: `retention_text` and `retention_images`, each 1 day / 7 days / 30 days / Forever. Both start with the value of the old one.

### 9.11 Backup

* History settings, group `backup_title` with `backup_info`: `backup_create` and `backup_restore`.
* **Back up:** a sheet with `backup_password`, `backup_repeat` and `backup_password_info` (at least 8 characters, `backup_mismatch`), the switch `backup_images` with their size (on), the line `backup_items` and
  a save button. Then the system's save dialog with the name "Nearclip 2026-12-25.nearclip", progress `backup_running`, and `backup_done` or `backup_failed`. The file is written next to its final name and
  moved when it is complete. Android gives access to one file only: there it is written under its name and deleted when it stays incomplete.
* **Restore:** the system's open dialog, `restore_open` with the password (`restore_wrong_password` stays in the sheet), then `restore_summary`, `backup_items` and `restore_info` with `restore_button`, progress `restore_running` and
  `restore_done`. Errors: `restore_not_backup`, `restore_newer`, `restore_damaged`. Double-clicking or opening a .nearclip file starts it as well (Mac, over the History settings, iOS, Android, Microsoft
  Store edition).
* With App lock on, both ask to unlock first.

### 9.12 What a device gets

* The sync settings of a device (Devices ▸ a device) keep "Send to this device" and "Receive from this device" and get the group `rules_title` with `rules_info`: switches `rules_text`, `rules_links`, `rules_images`,
  `rules_files` (computers only) and `rules_codes`, then `rules_times` with `rules_days` (seven round buttons in the order of the user's calendar), `rules_from` and `rules_to` (09:00 and 18:00 at first, Monday to Friday)
  and `rules_times_info`. "This device" has the same group as `rules_title_this`.
* The older switches "Include images" and "Include verification codes" between two devices only appear when one of them is off.
* A device with a rule shows it under its status in the list: "Links · Weekdays 09:00–18:00". Kinds in the order above, `rules_nothing` when all are off; `rules_every_day`, `rules_weekdays`, `rules_weekend` or short day names.
* When devices of the group are older than 1.7, `rules_old_devices` names them under the group.

### 9.13 Where received files go

* Sync settings: `files_folder` with `files_folder_info`: `files_folder_app` (default) or a folder from the system's dialog, shown by name (the top level of a phone's own files as "iPhone" or "iPad") with a button that opens it on computers.
* A file that arrived is written there under a free name ("Report (2).pdf") and then removed from Nearclip's own storage. The transfer list says `file_saved_to` with `file_show` on computers and opens the file on phones.
  Files copied on a computer (PROTOCOL 12.7) are still only put on the clipboard of the other computers; on phones they count as received files.
* When it cannot be written (folder gone, no permission, disk full), the file stays in Nearclip as before and the setting shows `files_folder_missing` until it works again. No file is ever lost or overwritten.

### 9.14 Files without asking

* Sync settings, group `receive_auto`: `receive_wifi` with `receive_always_ask` / `receive_up_to` 10 MB, 30 MB (default), 100 MB, 1 GB / `receive_any`, and `receive_mobile` (computers `receive_metered`) with `receive_wait` / `receive_up_to` 10 MB
  (default), 30 MB, 100 MB / `receive_same`.
* A file that waits shows `transfer_wait_wifi` with `receive_now` and Decline. It starts by itself on Wi-Fi.
* The texts of "Send copied files" and "Receive copied files automatically" no longer name 30 MB.

### 9.15 Sending from other Mac apps

* **Share menu:** a share extension with the content, "All my devices" (`share_all`) and the single devices, and Send. It hands the content to the running app, or starts it.
* **Services menu** (right click ▸ Services): `service_send` for selected text, images and files, to all devices.
* **Shortcuts:** the actions of 7.4 on the Mac too: Send Text to My Devices, Send Clipboard, Get Latest Item.
* Text and images become an ordinary copy from this Mac without touching its clipboard; files go to the devices the user picked, by Services as a copied batch (PROTOCOL 12.7).
* The share extension is off until the user turns it on. The row `share_menu` in General opens the system's list of them. Nearclip answers `nearclip://share` only when its own
  extension sent it. Services are silent when they work, otherwise an alert says why and offers what helps.

### 9.16 Sending from the Windows share sheet

Microsoft Store edition: Nearclip is a target for text, links, images and files. A small window shows the content, `share_all` and the single devices, and Send, then `share_sent` and closes. It does the same as 9.15.

### 9.17 Languages in images (Android)

Tesseract also reads Japanese, Chinese (simplified, traditional), Spanish and German. `ocr_languages` with `ocr_languages_info` in the History settings lists the seven languages with check boxes. At first the ones among the
phone's languages, English, and Korean when nothing else is chosen are on. At least one stays on. A change reads the images again that had no text.

### 9.18 Sensitive text on the clipboard

`setting_clear_sensitive` with `setting_clear_sensitive_info` under "Detect sensitive info", default on (PROTOCOL 14.8). It is greyed out while that is off.

### 9.19 Where the settings are

| Group | New |
|---|---|
| General (computers) | shortcut for pasting in order, share menu (Mac) |
| Sync | received files folder, files without asking |
| Privacy | clear sensitive text from the clipboard |
| History | retention for text and images, link titles, app names, languages in images, backup |

## 10. Additions in 1.8

Protocol: PROTOCOL.md section 15. **No new notifications.** All strings, in every language, are in `tools/l10n/strings-1.8.json`; the names in `code` are
its ids. Every new control has an accessibility label, works with the keyboard on computers and keeps its place when text is larger.

### 10.1 Keywords

* The item menu has `keywords_add`, or `keywords_edit` when there are some, after the folder entry, for everything that can be pinned. Computers also: ⌘K / Ctrl+K on the
  selected item.
* The editor says `keywords_title` and shows the item on one line, its keywords as "#account" each with a button that removes it (`keywords_remove`), and a field for the next
  one with the cursor in it (`keywords_hint` on computers, `keywords_new` with an Add button on phones). `keywords_info` stands below.
  * Enter or a comma (`,`, `，` or `、`) adds what was typed. Enter in an empty field, Done or Esc closes the editor, and what is still in the field counts too.
    Backspace in an empty field removes the last keyword. Every change is saved at once, also when the editor is closed in another way.
  * The field has the cursor from the first moment, so that nothing typed right after the shortcut is lost or reaches a button.
  * With 8 keywords the field takes no more and says `keywords_full`. On computers it keeps the cursor, so that Backspace and Enter still work.
* Rows show keywords after the folder or the pin, in the accent color: as many as there is room for, at least one, then "+2". While searching, the ones that were found
  come first and are filled, so it is clear why the item is there. The large view shows all of them. A copy of an item is one row with the others (4.4): it shows the keywords
  of the copy whose were changed last, and a change goes to every copy.
* The snippet editor has a row `keywords_title` with a field (`keywords_commas`).
* An item with keywords is pinned (PROTOCOL 15.2). "Clear history" and retention leave it alone like any pinned item.

### 10.2 Search

* The field says `search_hint`. What it finds and in which order is `rank` in `spec/search.py`. A search on the way counts: the text with the syllable that is still being put
  together is what is looked for, also while the system marks it as unfinished. A click on something else finishes the syllable first, in every field: a button that empties the
  field or saves would otherwise leave it there or out. A row found in an image shows the line with the first word that is in it (8.6).
* With results in the order of their rank there are no day headers, as before.
* On a phone the keyboard leaves room for a few rows. While the search is on, the card with the connection, the notes above the history and the button for sending make way for the
  results. The top bar of Android makes way too on a phone on its side.

### 10.3 Previews of links

* An address in a row, on a card or in a caption shows with its letters, as in a browser: "ko.wikipedia.org/wiki/대한민국" and not "…/wiki/%EB%8C%80%ED%95%9C…"
  (`legible` in `spec/link_titles.py`). What is copied, sent and opened stays as it is, and so does the whole address in the large view.
* `setting_link_previews` with `setting_link_previews_info` replaces the setting for titles (9.7). It keeps what the user chose there and stays off for everybody else.
* A link with a picture shows it in place of the link sign, cropped to fill. A picture that is at least 400 pixels wide and 1.2 times as wide as high gets a tile 1.6 times as wide
  as the others. Smaller and higher ones are mostly logos: they stay whole on white. The large view shows the picture above the title.
* Pictures from other devices show while the setting is off, too. They are hidden with everything else by App lock and "Hide Nearclip in screen sharing".

### 10.4 The history along the bottom of the screen (computers)

`look_title` on the page `window_page` of the settings: `look_popup` (default, the window of 4.4) or `look_bar`. Both open with the same shortcut and the icon, show the same items and
do the same things with the same keys. Each choice is a picture of a small desktop, and `look_try` opens the window.

* **Place.** The whole width of the screen with the mouse, at its lower edge and above the Dock or the taskbar, on every space and over full-screen apps. It slides up in 0.34 s and
  down in 0.18 s, and fades under Reduce Motion (on Windows it is there at once then, and also where another screen is below). A click elsewhere, Esc or the shortcut closes it.
* **Upper line:** the search field (with the cursor), the filters, a button per folder with its number of items, then `filter_button`, the state of the connection, card size, and
  settings. The icon for transfers and "Add Device…" are in a menu with the pause choices, as in the popup. What the keys do shows only where there is room left. More folders than
  there is room for can be scrolled, also with the wheel, and the one that is chosen with the keys comes into view. The button for a new snippet stays behind them, then without its
  text.
* **Cards** in one row, newest first. Pinned items stand at their time under "All" and lead the Pinned filter, ordered as in the popup. ← → select, ⌘← ⌘→ (Ctrl+PageUp and Ctrl+PageDown on Windows) go through the
  filters and folders, the wheel and the trackpad move the row. The row scrolls only as far as it takes to see the selected card and the beginning of the next.
  * A card: device and app with the icon of the app, the time, the content, and at the bottom folder, keywords and its number ⌘1–9. Short texts are large, long ones fade out, code is monospaced, colors
    fill the card, links show their picture, title and address, images fill it with their size in a corner.
  * An image on its way stands first, with its progress.
* **Size.** Dragging the upper edge changes the height between 280 and 440 and is remembered. Below that the cards become single lines (`card_small`, height 140). A double click on the edge and the button
  switch between both.
* **Dragging a card** onto a folder button pins it there (`folder_pinned` in the upper line). While a card is being dragged, the folders have the whole upper line, because a notice can leave no room for them. When a card leaves the bar, the bar steps aside, so that a text field below it can take the card. When another
  app takes it, the bar stays away; otherwise it comes back.
* What the popup shows over its list (snippet editor, keywords, folder names, shortcuts, QR code) stands in the middle of the bar's lower half of the screen, and banners in the upper line. The keywords editor takes the
  place of the upper line. App lock shows its page in the bar.
* The large view (9.3) opens above the bar.

### 10.5 Copying or pasting (computers)

* `choose_title`: Copy with `choose_copy_info` (default), or `choose_paste` with `choose_paste_info`. This is the setting that was "Paste after choosing from history", and it keeps its value. It applies to Enter,
  a click, a number and the first entry of the menu, in both looks and in the large view.
* Alt together with any of these does the other one, just that once (`choose_once_paste`, `choose_once_copy`). The menu has both, the usual one first. Shift+Enter still leaves out the formats, also together with Alt.
* The window gives the keys back at once when something is chosen: ⌘V right after Enter lands in the app in front. Copying shows a check mark on the row or card for 0.45 s before the window closes, pasting closes it right away.
* Pasting needs a permission on a Mac, for which macOS 27 has a new name and a list with a + instead of switches. No text names it. Without it, the item is copied, the card says `shortcut_copied` and
  `paste_not_allowed`, and the settings show `paste_allow_title` with `paste_allow_list` (macOS 27 and later) or `paste_allow_switch` and a button that opens the list. The App Store edition cannot paste for
  the user: it has none of these choices.
* While a list for pasting in order is on (9.1), what is chosen waits there for its turn as before.

### 10.6 The settings of the Mac

A window with a side bar and pages of rows on cards. Every page begins with its name and one sentence. A gear in the history window and ⌘, open it.

| Page | Rows |
|---|---|
| Devices | the devices as tiles with their sync settings, Add Device, Remote connection, the connection check, this Mac with its name, address and what it gets, leaving |
| `window_page` | the look, copying or pasting, card size, previews of links, apps |
| `page_exchange` | pausing, images, then when copying: files, photo locations, tracking; when receiving: the clipboard, toasts, links, files, sizes, the folder |
| `page_keeping` | storage, how long to keep what, search in images, backup, clearing the history |
| Privacy | sensitive text, screen sharing, App lock, apps to ignore, access to the clipboard, password managers, encryption |
| `page_keys` | the two shortcuts, the keys in the history window, shortcuts of pinned items |
| General | opening at login, the Share menu, version, updates, licenses |

* `settings_search` above the pages finds rows by their name and by other words for them, in the way of 10.2. A click or Enter on a result opens its page, scrolls to the row and lights it up for a moment. No result:
  `settings_none` with `settings_none_info`.
* The window remembers its size and place. A link from elsewhere in the app opens the page it is about.
* Windows keeps its settings window and gets the page `window_page` with the look, copying or pasting, card size, previews of links and apps.

## 11. Additions in 1.9

Protocol: PROTOCOL.md section 16. **No new notifications.** All strings, in every language, are in `tools/l10n/strings-1.9.json`; the names in `code` are
its ids. Every new control has an accessibility label, works with the keyboard on computers and keeps its place when text is larger.

### 11.1 Members that were away (PROTOCOL 16.2)

* Removing a device says `remove_body`. Members that are off and come back by themselves are shown as offline and not as "Reconnect needed". The connection check says
  `pair_merge_waiting` about them, as after a merge.

### 11.2 A larger history (PROTOCOL section 7)

* `history_limit` stands under the retention settings. The list, the bar, the search and the filters stay as quick with 10,000 items as with a hundred: nothing that goes through the whole
  history runs on the thread of the interface, and a change of one item does not rebuild the list. The history is stored in pieces, so that a copy writes a few kilobytes and not everything. HTML
  and RTF are read when they are needed and are not kept in memory.

### 11.3 The whole history (PROTOCOL 16.3)

* Pairing has `pair_import_history` with `pair_import_info` in place of the old switch, off at first.
* A device that joined without it has a row `history_get` with `history_get_info` above its history until it has been used or closed, and in the History settings until it has been used. Without a
  connected device it answers `history_get_offline`.
* While the history of another device comes in, `history_getting` stands there with a thin bar, also in the settings, and `history_got` for 5 s at the end. Nothing of it is announced, copied or shown as new.

### 11.4 Folders that fill themselves (PROTOCOL 16.4)

* The History settings have `sorting_title` with `sorting_info`: the rules, one row each with the folder in bold and under it what the rule asks for ("Links · github.com · Safari"), and `sorting_new`. Without a rule
  it says `sorting_none` and `sorting_example`. The menu of a folder has `sorting_fill`, which opens a new rule with that folder, or its rule when there is one.
* The editor has the folder (`folder_label`, the ones there are and `folder_new`), then `filter_kind` with a button per kind (Text, Links, Images, then `kind_phone`, `kind_email`, `kind_address`, `kind_account`,
  `kind_date`, `kind_color`), `sorting_words` with a field (`sorting_words_hint`, `keywords_commas`), `sorting_apps` with the apps in the history and `sorting_devices` with the devices of the group. Nothing chosen means
  `sorting_any`. Under them stands `sorting_all_fit`.
* `sorting_existing` with the number of items is a check box, off at first, shown when there are any. Saving with it on sorts them.
* Without a folder or a condition, saving is off and `sorting_needs` stands there. `sorting_delete` says `sorting_delete_info` and asks nothing.
* `sorting_old_devices` names devices of the group from before 1.9.
* A folder that comes into being through a rule is closed at first, on every device. In the popup and on phones the items of closed folders stand in the history at their time, with the sign and the name of
  the folder, except where only pinned items show. So what was just copied is at the top, as always, and does not vanish into a folder.

### 11.5 Kinds and days (PROTOCOL 16.5, 16.7)

* The filter menu (9.4) begins with `filter_kind`: `filter_any_kind`, `kind_phone`, `kind_email`, `kind_address`, `kind_account`, `kind_date`, `kind_color`. A chosen one is a chip like the others.
  Android has all of it in one menu, longer than a phone: a bar at its edge shows that it goes on, as in the menu of an item.
* Words in the search can stand for them and for days. `search_hint` says so. Items that only fit by meaning come after the others.
* What a text is gets worked out in the background and is remembered while the app runs.

### 11.6 Keeping the window open (computers)

* `keep_open` is a button with a pin next to the one for settings, in both looks. While it is on, a click elsewhere and choosing something leave the window where it is. Esc, the shortcut in the window and the
  button's second press end it. It is off again when the window opens the next time.
* What is chosen is copied, or pasted into the app that was used last (10.5), and that app has the keys right after it. The shortcut brings them back to the window. The popup can be dragged by its upper
  edge while it stays open.

### 11.7 Around an item

* While a search or a filter is on, item menus have `show_around`: both end, and the whole history shows with this item in the middle, selected and lit up for a moment. `around_back` stands above the
  list and brings the search, the filters and the place in the list back. It goes with the next search, or when the window closes.

### 11.8 Split and paste in order (computers, PROTOCOL 16.6)

* The menu of a text with at least two pieces has `split_queue` after `queue_title`. It starts a list (9.1) with them. With more than 50 the first 50 are in it, and the card says `split_first` in place of `queue_next` until the first
  paste. While a list is on, its pieces are added to it.
* While the row of cards is open on its screen, the card of the list stands above it. It comes down again when the row goes.

### 11.9 Entering a code (computers)

* The card for a verification code has `code_enter` with the name of the app in front, before Copy, where Nearclip may paste (10.5). It types the digits there with the keys of the number pad, 20 ms apart, once
  all modifier keys are up, and leaves the clipboard alone. The card then says `code_entered` for 1.5 s. Without a name it says `code_enter_here`. The card never takes the focus.
* The App Store edition of the Mac and a Mac without the permission only have Copy, as before.

### 11.10 One QR code (PROTOCOL 16.9)

* `my_qr_caption` stands with the code. A device that shows a new code because the old one has expired does so as before.

### 11.11 Taking back (PROTOCOL 16.8)

* Item menus have `take_back` under Delete for everything that was copied in the last hour. It acts at once, on every copy of the same content from the last hour, and has no Undo. The notice says `taken_back`, or
  `taken_back_old` with the names of devices from before 1.9.
* On phones the notice after sending something has `take_back_short` for 10 s.

### 11.12 Nearby over Bluetooth (PROTOCOL 16.10)

* On the devices page, under Remote connection: `nearby_title` with the mark `beta`, off at first, `nearby_info` and on iPhone and iPad `nearby_open`. Turning it on asks for the permission of the system. Under it stands one line with
  `nearby_off`, `nearby_denied` (with a button to the settings of the system) or `nearby_unsupported` when one of them applies, or else `nearby_looking` while a member is not connected.
* A device that is connected this way says `connected_nearby`, and its page `nearby_waits`.

### 11.13 See-through windows (Windows)

* The history in both looks, the card for pasting in order, the toasts and the large view let what is behind them shine through, blurred, as on a Mac: the acrylic of the system with a tint of its own
  for light and dark. It stays like that while the window does not have the focus. Cards and rows are a little more solid than the window, so that every text keeps a contrast of 4.5:1 over a white and
  over a black background.
* With "Transparency effects" off, in battery saver, with high contrast, in a remote session and on systems without it, the windows have a solid color as before. They follow a change while they are open.

## 12. Additions in 1.10

Protocol: PROTOCOL.md section 17. **No new notifications.** All strings, in every language, are in `tools/l10n/strings-1.10.json`; the names in `code` are
its ids. Every new control has an accessibility label, works with the keyboard on computers and keeps its place when text is larger.

### 12.1 The popup begins with what was copied last (computers)

* The list of the popup (4.4) begins with today. Pinned items stand at their time with the pin or the name of their folder, like the cards along the bottom of the screen (10.4), so that ⌘1 / Ctrl+1 is
  what was copied last.
* Under the filters stands one line with a button per folder and its number of items, the same buttons as in 10.4, when there are folders. It scrolls sideways when there are more than there is room
  for, also with the wheel, and the chosen one comes into view. A click shows what is in the folder, another one ends that. A right click has the menu of the folder. An item dragged onto a button is pinned
  there (`folder_pinned`).
* ⌘← ⌘→ (Ctrl+PageUp and Ctrl+PageDown on Windows) go through the filters and the folders, as in 10.4. In both looks the window opens with All: the filter and the folder of the last visit do not stay.
* The filter Pinned is as before: what is in no folder first, with the button for a new snippet, then a group per folder that can be closed.
* Phones keep the pinned items at the top.

### 12.2 The settings of Windows

They have the pages of 10.6 with the same names, sentences and order, the search above the pages, and rows on cards as in the settings of Windows 11. A gear in the history window opens them. What only Windows has:

| Page | Rows of Windows |
|---|---|
| Devices | the firewall, next to the connection check |
| Privacy | — |
| General | opening at sign-in, colors, language, version, updates (12.3), licenses |

* The search finds rows by their name and by other words for them (10.2), also with a syllable that is still being put together. A click or Enter on a result opens its page, brings the row into view and lights it up
  for a moment. Esc empties the field. Without a result: `settings_none` with `settings_none_info`.
* Ctrl+F and Ctrl+E put the cursor into the search. The window remembers its size and place. A link from elsewhere in the app opens the page it is about, and old names of pages in it still work.

### 12.3 Updates of direct downloads (computers, PROTOCOL 17.2)

* Only for the Mac app and the Windows ZIP from GitHub. The editions from a store say nothing about updates, because the store installs them.
* Nearclip looks for a new version a minute after it was started and then once a day, and when the page General opens. `update_auto` with `update_auto_info` turns the daily look off.
* When there is one, the gear in the history window has a dot in the accent color, in both looks, with `update_available` as its tip and for screen readers, and opens General. The menu of the menu bar or tray icon has
  `update_to`, which does the same as the button there. The page General has a dot in the list of pages and begins with a card: `update_available`, `update_info`, the button `update_now` and a link `update_notes` to the page of the version.
* **One button.** It downloads (`update_loading` with "12 / 26 MB", a bar and Cancel), checks and installs (`update_installing`). Then Nearclip starts again with the settings open at General, which say `update_done` in
  place of the card. Files on their way between devices go on where they were.
* When something goes wrong, nothing has changed and the version that was there goes on running. The card says `update_failed`, `update_untrusted`, or that Nearclip cannot be replaced where it is (Mac: move it to
  the Applications folder, Windows: `update_folder`), and offers "Try again" and `update_by_hand`, which opens the page of the version.
* Pasting in order, a search, an editor that is open: nothing of that is lost without a click on the button, because nothing happens by itself.

### 12.4 Shorter menus

The menu of an item (8.1) shows what is used often. The rest stands under `menu_more` before the last line. This order replaces the one of 8.1; what does not apply is left out as before.

| First level | More |
|---|---|
| 1. Copy, `choose_paste` (10.5) | 1. `view_large` (computers; they have Space for it) |
| 2. `view_large` (phones) | 2. `copy_plain` · `copy_clean` |
| 3. Show / Hide (sensitive) · Edit (snippets) · Copy text, `qr_copy` and `qr_open` (images) | 3. `show_qr` |
| 4. What the content is for: `copy_as` ▸ (colors), Open link and `open_on` ▸ (links), or up to three of `pay_with` (12.6), `action_call`, `action_email`, `action_maps`, `action_open`, `action_calendar` | 4. `folder_move` ▸ · `keywords_add` · the shortcut of a pinned item (9.2) |
| 5. Send to device ▸ · Retry | 5. `select` · `split_queue` · `show_around` |
| 6. Pin / Unpin | 6. Save image (phones) |
| 7. Share (phones) | 7. `take_back` |
| 8. `menu_more` ▸ | |
| 9. Delete from all devices | |

* In a menu of the system `menu_more` is a submenu. In the sheet of Android it opens in place, under its line, and the sheet grows.
* A plain text has five or six lines this way, and seven with the Mac's and the Windows ZIP's `choose_paste`. The large view and the menu of several items stay as they are.

### 12.5 Choosing with the keys held (computers)

* The history shortcut opens the window as before. While its modifier keys stay down, pressing the letter again selects the next item, with Shift the one before, and the arrow keys work too. Letting go chooses the selected item
  like Enter: it is copied or pasted as set in 10.5. Quick users press ⌃⌘V V and let go: that is the copy before the last one.
* Letting go without having pressed anything again leaves the window open, as before, and the shortcut closes it once its keys were up.
* While an item is about to be chosen, the last line of the popup, and the place for news in the row at the bottom of the screen, say `hold_copy` or `hold_paste`. Esc closes the window without choosing. A click ends it
  too.
* A key that stays down and repeats counts once. Nothing happens while App lock is locked. When nothing is in the list, the window stays open.
* The row of the history shortcut in the settings says `hold_info` with the modifier keys and the letter of the shortcut the user has.

### 12.6 Sending money (phones, PROTOCOL 17.1)

* The menu of a text with the number of an account at a Korean bank has `pay_with` for each app of the list in PROTOCOL 17.1 that is installed, with the bank and the number as a second line. It opens the app with both filled
  in. The amount and everything after it are up to the user and the app.
* Before that the number is put on the clipboard of this device, so that it can be pasted should the app change its links. When the app does not open, the notice says `pay_failed`.
* A text with several accounts has an entry for each, three at most.

### 12.7 Android 17

* An app for Android 17 needs the permission `ACCESS_LOCAL_NETWORK` to reach devices on the same network. Android asks for it with the words of its group "Nearby devices", and gives it without asking to
  somebody who has allowed Bluetooth before.
* The first start asks for it on the page of permissions with `network_allow` and `network_allow_info`. After an update the history begins with a card with the same words and "Allow", until it is allowed. When Android does
  not ask any more, the button opens the settings of the app.
* While it is missing, the notification for the background connection says `network_notification`, and the connection check says `check_local_network` with `fix_allow`.
* As soon as it is allowed the devices connect, without a restart. Older versions of Android show none of this.
