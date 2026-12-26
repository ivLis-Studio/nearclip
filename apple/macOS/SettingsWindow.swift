import AppKit
import NearclipKit
import SwiftUI

/// The pages of the settings (DESIGN.md §10.6).
enum SettingsPage: String, CaseIterable, Identifiable {
    case devices, window, exchange, keeping, privacy, keys, general
    var id: String { rawValue }

    var title: String {
        switch self {
        case .devices: return String(localized: "Devices")
        case .window: return String(localized: "History window")
        case .exchange: return String(localized: "Send and receive")
        case .keeping: return String(localized: "Storage and backup")
        case .privacy: return String(localized: "Privacy")
        case .keys: return String(localized: "Shortcuts")
        case .general: return String(localized: "General")
        }
    }

    var about: LocalizedStringKey {
        switch self {
        case .devices: return "The devices that share your clipboard."
        case .window: return "What opens when you press the shortcut."
        case .exchange: return "What goes to your other devices, and what happens when something arrives."
        case .keeping: return "How long the history stays, and a copy of it."
        case .privacy: return "What stays out of the history, and what is hidden."
        case .keys: return "Keys that work anywhere, and keys in the history window."
        case .general: return MacSystem.updatesItself ? "Opening at login, the Share menu and updates." : "Opening at login and the Share menu."
        }
    }

    var symbol: String {
        switch self {
        case .devices: return "laptopcomputer.and.iphone"
        case .window: return "rectangle.bottomthird.inset.filled"
        case .exchange: return "arrow.left.arrow.right"
        case .keeping: return "archivebox"
        case .privacy: return "hand.raised"
        case .keys: return "command"
        case .general: return "gearshape"
        }
    }
}

/// Which page shows, what is being looked for, and the row that a result led to.
@MainActor
@Observable
final class SettingsNavigation {
    var page = SettingsPage.devices
    /// What the search field holds, and what can be read in it, with the syllable that is still being put together (DESIGN.md §10.2).
    var query = "" { didSet { typed = query } }
    var typed = ""
    /// The row that shines for a moment.
    private(set) var highlight: String?
    /// A backup that was opened in Finder, for the sheet on the page about storage (DESIGN.md §9.11).
    var restoring: BackupSource?
    /// The rule being made or changed on the same page (§11.4).
    var rule: RuleDraft?

    func show(_ page: SettingsPage) {
        (query, highlight) = ("", nil)
        self.page = page
    }

    func show(_ item: SettingsItem) {
        // Both at once, so that the page is made with the right row shining. With an animation it would be made before.
        query = ""
        highlight = item.id
        page = item.page
        DispatchQueue.main.asyncAfter(deadline: .now() + 1.8) { [weak self] in
            if self?.highlight == item.id { withAnimation(.easeOut(duration: 0.5)) { self?.highlight = nil } }
        }
    }

    /// The settings with this name first, then those that are about it.
    var found: [SettingsItem] {
        let search = HistorySearch(typed)
        let named = SettingsItem.all.filter { search.rank(keywords: [], fields: [$0.title]) != nil }
        let others = SettingsItem.all.filter { item in
            !named.contains { $0.id == item.id } && search.rank(keywords: [], fields: [item.title, item.detail ?? "", item.words, item.page.title]) != nil
        }
        return named + others
    }
}

struct SettingsView: View {
    let model: AppModel
    @Bindable var nav: SettingsNavigation
    let windows: WindowManager
    @FocusState private var isSearching: Bool
    private static let searchHint = String(localized: "Search settings")

    var body: some View {
        HStack(spacing: 0) {
            sidebar
                .frame(width: 232)
                .background(Color.primary.opacity(0.03))
            Divider().opacity(0.6)
            Group {
                if nav.typed.isEmpty { page } else { results }
            }
            .transition(.identity)
            .frame(maxWidth: .infinity, maxHeight: .infinity)
        }
        .background(Color(nsColor: .windowBackgroundColor))
        .ignoresSafeArea()
        .environment(nav)
        // SwiftUI passes a syllable of Korean on only when it is finished.
        .onReceive(NotificationCenter.default.publisher(for: NSText.didChangeNotification)) { note in
            guard let editor = note.object as? NSTextView, (editor.delegate as? NSTextField)?.hint == Self.searchHint else { return }
            nav.typed = editor.string
        }
    }

    // MARK: Side bar

    private var sidebar: some View {
        VStack(alignment: .leading, spacing: 2) {
            HStack(spacing: 6) {
                Image(systemName: "magnifyingglass").font(.system(size: 11.5, weight: .medium)).foregroundStyle(.secondary)
                TextField(Self.searchHint, text: $nav.query)
                    .textFieldStyle(.plain)
                    .font(.system(size: 12.5))
                    .focused($isSearching)
                    .onSubmit { if let first = nav.found.first { open(first) } }
                    .onExitCommand { nav.query = "" }
                    .accessibilityIdentifier("settings.search")
                if !nav.typed.isEmpty {
                    Button { nav.query = "" } label: { Image(systemName: "xmark.circle.fill").foregroundStyle(.tertiary) }
                        .buttonStyle(.plain)
                        .accessibilityLabel(Text("Clear search"))
                }
            }
            .padding(.horizontal, 10)
            .frame(height: 29)
            .background(RoundedRectangle(cornerRadius: 9, style: .continuous).fill(Color.primary.opacity(0.06)))
            .padding(.bottom, 10)
            ForEach(SettingsPage.allCases) { page in
                PageRow(page: page, isOn: nav.typed.isEmpty && nav.page == page, news: page == .general ? windows.macSettings.newVersion : nil) { nav.show(page) }
            }
            Spacer(minLength: 0)
            HStack(spacing: 9) {
                Image("BrandMark").resizable().frame(width: 30, height: 30).clipShape(RoundedRectangle(cornerRadius: 8, style: .continuous)).accessibilityHidden(true)
                VStack(alignment: .leading, spacing: 1) {
                    Text(verbatim: "Nearclip").font(.system(size: 12.5, weight: .semibold))
                    Text(verbatim: String(localized: "Version \(MacSystem.appVersion)")).font(.system(size: 11)).foregroundStyle(.secondary)
                }
            }
            .padding(.leading, 6)
        }
        .padding(.horizontal, 12)
        // Below the buttons of the window.
        .padding(.top, 50)
        .padding(.bottom, 14)
    }

    private struct PageRow: View {
        let page: SettingsPage
        let isOn: Bool
        /// A version that can be had there.
        let news: String?
        let action: () -> Void
        @State private var isHovered = false

        var body: some View {
            Button(action: action) {
                HStack(spacing: 10) {
                    Image(systemName: page.symbol).font(.system(size: 13, weight: .medium)).frame(width: 22)
                    Text(verbatim: page.title).font(.system(size: 13, weight: isOn ? .semibold : .medium)).lineLimit(1).minimumScaleFactor(0.85)
                    Spacer(minLength: 0)
                    if let news { NewsDot(version: news) }
                }
                .foregroundStyle(isOn ? AnyShapeStyle(Brand.iris) : AnyShapeStyle(.primary.opacity(0.8)))
                .padding(.horizontal, 9)
                .frame(height: 33)
                .background(RoundedRectangle(cornerRadius: 10, style: .continuous).fill(isOn ? Brand.iris.opacity(0.14) : Color.primary.opacity(isHovered ? 0.05 : 0)))
                .contentShape(Rectangle())
            }
            .buttonStyle(.plain)
            .onHover { isHovered = $0 }
            .accessibilityAddTraits(isOn ? .isSelected : [])
            .accessibilityIdentifier("settings.page." + page.rawValue)
        }
    }

    // MARK: Search

    private func open(_ item: SettingsItem) {
        isSearching = false
        nav.show(item)
    }

    private var results: some View {
        let found = nav.found
        return ScrollView {
            VStack(alignment: .leading, spacing: 18) {
                if found.isEmpty {
                    VStack(spacing: 6) {
                        Text("No setting found for “\(nav.typed)”").font(.system(size: 15, weight: .semibold))
                        Text("Try another word.").font(.system(size: 12.5)).foregroundStyle(.secondary)
                    }
                    .frame(maxWidth: .infinity)
                    .padding(.top, 150)
                } else {
                    Text("Results").font(.system(size: 24, weight: .bold))
                    Block {
                        ForEach(found) { item in
                            Button { open(item) } label: {
                                HStack(spacing: 12) {
                                    Image(systemName: item.page.symbol).font(.system(size: 13, weight: .medium)).foregroundStyle(Brand.iris).frame(width: 22)
                                    Text(verbatim: item.title).font(.system(size: 13, weight: .medium)).multilineTextAlignment(.leading)
                                    Spacer(minLength: 8)
                                    Text(verbatim: item.page.title).font(.system(size: 12)).foregroundStyle(.secondary)
                                    Image(systemName: "chevron.right").font(.system(size: 10, weight: .semibold)).foregroundStyle(.tertiary)
                                }
                                .padding(.horizontal, 16)
                                .padding(.vertical, 12)
                                .contentShape(Rectangle())
                            }
                            .buttonStyle(.plain)
                            .accessibilityIdentifier("settings.result")
                            .overlay(alignment: .bottom) { RowLine() }
                        }
                    }
                }
            }
            .frame(maxWidth: 620, alignment: .leading)
            .frame(maxWidth: .infinity)
            .padding(.horizontal, 30)
            .padding(.top, 46)
            .padding(.bottom, 30)
        }
    }

    // MARK: Pages

    private var page: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 22) {
                VStack(alignment: .leading, spacing: 3) {
                    Text(verbatim: nav.page.title).font(.system(size: 24, weight: .bold)).accessibilityAddTraits(.isHeader)
                    Text(nav.page.about).font(.system(size: 13)).foregroundStyle(.secondary)
                }
                switch nav.page {
                case .devices: DevicesPage(model: model, windows: windows)
                case .window: WindowPage(model: model, settings: windows.macSettings, tryIt: windows.openHistory)
                case .exchange: ExchangePage(model: model)
                case .keeping: KeepingPage(model: model, nav: nav)
                case .privacy: PrivacyPage(model: model)
                case .keys: KeysPage(model: model, settings: windows.macSettings, shortcuts: windows.shortcuts)
                case .general: GeneralPage(model: model, windows: windows)
                }
            }
            .frame(maxWidth: 620, alignment: .leading)
            .frame(maxWidth: .infinity)
            .padding(.horizontal, 30)
            .padding(.top, 46)
            .padding(.bottom, 30)
        }
        // Every page begins at its top.
        .id(nav.page)
    }
}

extension NSTextField {
    /// What it says while it is empty.
    var hint: String { placeholderAttributedString?.string ?? placeholderString ?? "" }
}

// MARK: - What can be looked for

/// A setting: its row, and what the search finds it by.
struct SettingsItem: Identifiable {
    let id: String
    let page: SettingsPage
    let title: String
    var detail: String?
    /// Other words for it, which nobody sees.
    var words = ""

    static let tiles = SettingsItem(id: "tiles", page: .devices, title: String(localized: "My devices"), words: "add pair battery 추가 연결 삭제 배터리")
    static let remote = SettingsItem(id: "remote", page: .devices, title: String(localized: "Sync across networks"),
                                     detail: String(localized: "Keeps your devices connected on different networks — home, office or mobile data. Uses a free Tailscale account; clips stay end-to-end encrypted."),
                                     words: "remote connection vpn 원격 연결 외부")
    static let nearby = SettingsItem(id: "nearby", page: .devices, title: String(localized: "Nearby over Bluetooth"),
                                     detail: String(localized: "Without a shared network, texts, codes and small images go to devices close by over Bluetooth. Turn it on on both."),
                                     words: "bluetooth offline 블루투스 근처 오프라인")
    static let check = SettingsItem(id: "check", page: .devices, title: String(localized: "Check connection"),
                                    detail: String(localized: "If a device doesn’t connect, this finds out why."), words: "problem offline 문제 안 돼요 진단")
    static let name = SettingsItem(id: "name", page: .devices, title: String(localized: "Name"), detail: String(localized: "Your other devices see this name."), words: "rename 이름")
    static let ownRule = SettingsItem(id: "ownRule", page: .devices, title: String(localized: "What this device gets"), words: "rules times 규칙 시간")
    static let leave = SettingsItem(id: "leave", page: .devices, title: String(localized: "Leave my devices"),
                                    detail: String(localized: "This Mac stops syncing and starts over with a new, empty group. History stays on this Mac."), words: "reset 초기화")

    static let look = SettingsItem(id: "look", page: .window, title: String(localized: "Look"), words: "popup bar bottom dock 팝업 하단 바 아래 창 위치")
    static let choose = SettingsItem(id: "choose", page: .window, title: String(localized: "When you choose an item"),
                                     words: "copy paste enter accessibility permission 복사 바로 붙여넣기 자동 엔터 권한 손쉬운 사용")
    static let cardSize = SettingsItem(id: "cardSize", page: .window, title: String(localized: "Card size"), words: "large small height 크기 높이")
    static let linkPreviews = SettingsItem(id: "linkPreviews", page: .window, title: String(localized: "Show previews of links"),
                                           detail: String(localized: "When you copy a link on this device, Nearclip opens the page once for its title and picture. Sign-in links and others that may work only once are left alone."),
                                           words: "og:image title website 제목 사진 그림 사이트")
    static let rememberApp = SettingsItem(id: "rememberApp", page: .window, title: String(localized: "Remember which app it came from"),
                                          detail: String(localized: "History shows it next to the device. Your other devices see it too."), words: "source icon 출처 아이콘")

    static let pause = SettingsItem(id: "pause", page: .exchange, title: String(localized: "Pause syncing"), words: "stop off 중지 멈춤 끄기")
    static let images = SettingsItem(id: "syncImages", page: .exchange, title: String(localized: "Sync images"), words: "photo picture 사진")
    static let sendFiles = SettingsItem(id: "sendCopiedFiles", page: .exchange, title: String(localized: "Send copied files"),
                                        detail: String(localized: "Files you copy in Finder go to your other computers, up to 200 MB at a time."))
    static let photoLocation = SettingsItem(id: "removePhotoLocation", page: .exchange, title: String(localized: "Remove location from photos"),
                                            detail: String(localized: "Copied photos reach your other devices without the place they were taken. Files stay unchanged."), words: "gps exif metadata 메타데이터")
    static let cleanLinks = SettingsItem(id: "cleanLinks", page: .exchange, title: String(localized: "Remove tracking from links"),
                                         detail: String(localized: "Links you copy here reach your other devices without parts like utm_source or fbclid."))
    static let autoApply = SettingsItem(id: "autoApply", page: .exchange, title: String(localized: "Copy incoming clips automatically"), words: "clipboard 클립보드 자동 복사")
    static let toasts = SettingsItem(id: "showToasts", page: .exchange, title: String(localized: "Show a notification when a clip arrives"), words: "toast 토스트 알림")
    static let openLinks = SettingsItem(id: "openLinks", page: .exchange, title: String(localized: "Open links from my devices"),
                                        detail: String(localized: "Only when you choose “Open on…” on another device."), words: "browser 브라우저")
    static let receiveFiles = SettingsItem(id: "receiveCopiedFiles", page: .exchange, title: String(localized: "Receive copied files automatically"),
                                           detail: String(localized: "Files copied on another computer arrive ready to paste."), words: "download 다운로드")
    static let receiveWifi = SettingsItem(id: "receiveWifi", page: .exchange, title: String(localized: "On Wi-Fi or Ethernet"), words: "size limit receive files ask 크기 용량 묻지 않고 받기")
    static let receiveMobile = SettingsItem(id: "receiveMobile", page: .exchange, title: String(localized: "On a hotspot or metered connection"), words: "size limit receive files ask 크기 용량 묻지 않고 받기")
    static let filesFolder = SettingsItem(id: "filesFolder", page: .exchange, title: String(localized: "Save received files to"),
                                          detail: String(localized: "Files other devices send are saved there right away."), words: "folder download 폴더 다운로드")

    static let storage = SettingsItem(id: "storage", page: .keeping, title: String(localized: "Storage"), words: "space size delete received files 용량 비우기")
    static let retentionText = SettingsItem(id: "retentionText", page: .keeping, title: String(localized: "Keep text and links for"), words: "days delete retention 기간 삭제")
    static let retentionImages = SettingsItem(id: "retentionImages", page: .keeping, title: String(localized: "Keep images for"), words: "days delete retention 기간 삭제")
    static let earlier = SettingsItem(id: "earlier", page: .keeping, title: String(localized: "Get the earlier history"), words: "whole import 전체 기록 가져오기")
    static let sorting = SettingsItem(id: "sorting", page: .keeping, title: String(localized: "Automatic folders"),
                                      detail: String(localized: "What you copy goes into a folder by itself when it fits a rule. It gets pinned, so it stays until you delete it."), words: "rule filter sort 규칙 분류 정리 자동")
    static let searchImages = SettingsItem(id: "searchImages", page: .keeping, title: String(localized: "Search text in images"),
                                           detail: String(localized: "Reads the text in copied images on your devices. Nothing is uploaded."), words: "ocr 인식")
    static let backup = SettingsItem(id: "backup", page: .keeping, title: String(localized: "Backup"),
                                     detail: String(localized: "Keeps history and pinned items in one file, locked with a password."), words: "restore export import 복원 내보내기 가져오기")
    static let clear = SettingsItem(id: "clear", page: .keeping, title: String(localized: "Clear history"), detail: String(localized: "Deletes unpinned clips on all of your devices."), words: "delete 삭제")

    static let sensitive = SettingsItem(id: "detectSensitive", page: .privacy, title: String(localized: "Detect sensitive info"),
                                        detail: String(localized: "Card numbers, API keys and private keys you copy are hidden in history and deleted from every device after 10 minutes."), words: "password token 비밀번호 토큰")
    static let clearSensitive = SettingsItem(id: "clearSensitive", page: .privacy, title: String(localized: "Clear them from the clipboard too"),
                                             detail: String(localized: "3 minutes after copying, unless you copied something else."))
    static let hideInCapture = SettingsItem(id: "hideInCapture", page: .privacy, title: String(localized: "Hide Nearclip in screen sharing"),
                                            detail: String(localized: "Your clips don’t show up in calls, recordings or screenshots."), words: "zoom 줌 캡처")
    static let appLock = SettingsItem(id: "appLock", page: .privacy, title: String(localized: "App lock"), words: "touch id password 지문 암호 잠금")
    static let lockAfter = SettingsItem(id: "lockAfter", page: .privacy, title: String(localized: "Lock after"))
    static let ignored = SettingsItem(id: "ignored", page: .privacy, title: String(localized: "Ignore copies from these apps"),
                                      detail: String(localized: "Items that password managers mark as private are never recorded or synced."), words: "exclude 제외 1password 암호 관리자")
    static let access = SettingsItem(id: "access", page: .privacy, title: String(localized: "Clipboard access"), words: "permission 권한 허용")
    static let encryption = SettingsItem(id: "encryption", page: .privacy, title: String(localized: "Encryption"),
                                         detail: String(localized: "Your devices talk to each other directly on your local network. Everything is end-to-end encrypted with keys that only your devices hold — there is no server and no account."))

    static let historyKeys = SettingsItem(id: "historyKeys", page: .keys, title: String(localized: "Show history"), words: "shortcut hotkey hold next 핫키 누른 채 다음 항목")
    static let queueKeys = SettingsItem(id: "queueKeys", page: .keys, title: String(localized: "Paste in order"),
                                        detail: String(localized: "Press it, copy several things, then paste as usual. Each paste takes the next one."), words: "shortcut hotkey queue 핫키 여러 개")
    static let itemKeys = SettingsItem(id: "itemKeys", page: .keys, title: String(localized: "Pinned items"), words: "shortcut hotkey 핫키")

    static let atLogin = SettingsItem(id: "atLogin", page: .general, title: String(localized: "Open at login"), words: "start launch 시작 부팅 자동 실행")
    static let shareMenu = SettingsItem(id: "shareMenu", page: .general, title: String(localized: "Share menu"),
                                        detail: String(localized: "Turn on Nearclip there once, then you can send from any app."), words: "extension 확장")
    static let looksForUpdates = SettingsItem(id: "looksForUpdates", page: .general, title: String(localized: "Look for updates once a day"),
                                              detail: String(localized: "Nearclip only asks GitHub for the newest version. It never installs anything by itself."), words: "version automatic check 버전 자동 새 버전")
    static let about = SettingsItem(id: "about", page: .general, title: String(localized: "About"), words: "version update license 버전 업데이트 라이선스 오픈소스")

    static let all = [tiles, remote, nearby, check, name, ownRule, leave, look, choose, cardSize, linkPreviews, rememberApp, pause, images, sendFiles, photoLocation, cleanLinks, autoApply, toasts,
                      openLinks, receiveFiles, receiveWifi, receiveMobile, filesFolder, storage, retentionText, retentionImages, sorting, searchImages, backup, clear, sensitive, clearSensitive,
                      hideInCapture, appLock, ignored, access, encryption, historyKeys, queueKeys, itemKeys, atLogin, shareMenu, looksForUpdates, about]
        .filter { (MacSystem.offersPaste || $0.id != choose.id) && (MacSystem.updatesItself || $0.id != looksForUpdates.id) }
}
