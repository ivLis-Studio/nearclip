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

One order everywhere, leaving out what does not apply. Existing actions keep their labels.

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
* Delete asks `delete_selected_title` and removes them everywhere. Pinned items are included; the question is the safeguard.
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

