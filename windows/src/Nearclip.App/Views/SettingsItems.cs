using Nearclip.App.Model;

namespace Nearclip.App.Views;

/// <summary>A page of the settings (DESIGN.md §12.2), with the sentence under its title.</summary>
/// <param name="Name">For "--show settings:<name>".</param>
internal sealed record SettingsPage(string Name, string Glyph, string Title, string Info)
{
    public static readonly SettingsPage
        Devices = New("devices", "\uE772", "Page_Devices", "PageDevicesInfo"),
        Window = New("window", "\uE737", "WindowPage", "WindowPageInfo"),
        Exchange = New("exchange", "\uE8AB", "PageExchange", "PageExchangeInfo"),
        Keeping = New("keeping", "\uE7B8", "PageKeeping", "PageKeepingInfo"),
        Privacy = New("privacy", "\uE72E", "Page_Privacy", "PagePrivacyInfo"),
        Keys = New("keys", "\uE765", "PageKeys", "PageKeysInfo"),
        General = New("general", "\uE713", "Page_General", Updates.AreHere ? "PageGeneralInfo" : "PageGeneralInfoStore");

    public static readonly IReadOnlyList<SettingsPage> All = [Devices, Window, Exchange, Keeping, Privacy, Keys, General];

    static SettingsPage New(string name, string glyph, string title, string info) => new(name, glyph, Loc.S(title), Loc.S(info));

    /// <summary>The page with this name, also with the one it had before 1.10. Null: there is none.</summary>
    public static SettingsPage? Named(string name) => All.FirstOrDefault(page => page.Name == name switch { "history" => "keeping", "about" => "general", _ => name });
}

/// <summary>A setting: what its row on the page says, and what the search finds it by.</summary>
/// <param name="Words">Other words for it, which nobody sees.</param>
internal sealed record SettingsItem(string Id, SettingsPage Page, string Glyph, string Title, string Detail, string Words)
{
    public static readonly SettingsItem
        // A list and not a card, like some others.
        Devices = New("devices", SettingsPage.Devices, "", "MyDevices", words: "add pair remove battery 추가 연결 삭제 배터리"),
        Remote = New("remote", SettingsPage.Devices, "\uE774", "Remote_Toggle", "Remote_Body", "remote connection vpn tailscale 원격 연결 외부"),
        Nearby = New("nearby", SettingsPage.Devices, "\uE702", "NearbyTitle", "NearbyInfo", "bluetooth offline 블루투스 근처 오프라인"),
        Firewall = New("firewall", SettingsPage.Devices, "\uEA18", "Firewall_Title", "Firewall_Body", "block allow network 차단 허용 네트워크"),
        Check = New("check", SettingsPage.Devices, "\uE9D9", "CheckTitle", "CheckInfo", "problem offline 문제 안 돼요 진단"),
        Name = New("name", SettingsPage.Devices, "\uE7F4", "Gen_Name", "Gen_NameBody", "rename 이름"),
        Address = New("address", SettingsPage.Devices, "\uE968", "Dev_Address", "Dev_AddressBody", "ip port 포트"),
        OwnRule = New("ownRule", SettingsPage.Devices, "\uE71C", "RulesTitleThis", "RulesInfo", "rules times 규칙 시간"),
        Leave = New("leave", SettingsPage.Devices, "\uE89B", "Dev_LeaveTitle", "Dev_LeaveBody", "reset 초기화"),

        Look = New("look", SettingsPage.Window, "", "LookTitle", words: "popup bar bottom taskbar 팝업 하단 바 아래 창 위치"),
        Choose = New("choose", SettingsPage.Window, "", "ChooseTitle", words: "copy paste enter 복사 바로 붙여넣기 자동 엔터"),
        CardSize = New("cardSize", SettingsPage.Window, "\uE8A9", "CardSize", words: "large small height 크기 높이"),
        LinkPreviews = New("linkPreviews", SettingsPage.Window, "\uE71B", "SettingLinkPreviews", "SettingLinkPreviewsInfo", "title picture website 제목 사진 그림 사이트"),
        SourceApps = New("sourceApps", SettingsPage.Window, "\uECAA", "SettingSourceApp", "SettingSourceAppInfo", "source icon 출처 아이콘"),

        Pause = New("pause", SettingsPage.Exchange, "\uE769", "PauseSyncing", "Gen_PauseBody", "stop off 중지 멈춤 끄기"),
        Images = New("images", SettingsPage.Exchange, "\uE91B", "Gen_SyncImages", "Gen_SyncImagesBody", "photo picture 사진"),
        SendFiles = New("sendFiles", SettingsPage.Exchange, "\uE898", "SendFiles_Title", "SendFiles_Body"),
        PhotoLocation = New("photoLocation", SettingsPage.Exchange, "\uE707", "SettingPhotoLocation", "SettingPhotoLocationInfo", "gps exif metadata 메타데이터"),
        CleanLinks = New("cleanLinks", SettingsPage.Exchange, "\uE71B", "SettingCleanLinks", "SettingCleanLinksInfo"),
        AutoApply = New("autoApply", SettingsPage.Exchange, "\uE8C8", "Gen_AutoApply", "Gen_AutoApplyBody", "clipboard 클립보드 자동 복사"),
        Toasts = New("toasts", SettingsPage.Exchange, "\uEA8F", "Gen_Toasts", "Gen_ToastsBody", "toast 토스트 알림"),
        OpenLinks = New("openLinks", SettingsPage.Exchange, "\uE8A7", "SettingOpenLinks", "SettingOpenLinksInfo", "browser 브라우저"),
        ReceiveFiles = New("receiveFiles", SettingsPage.Exchange, "\uE896", "ReceiveFiles_Title", "ReceiveFiles_Body", "download 다운로드"),
        ReceiveWifi = New("receiveWifi", SettingsPage.Exchange, "\uE701", "ReceiveWifi", "ReceiveAutoInfo", "size limit receive files ask 크기 용량 묻지 않고 받기"),
        ReceiveMetered = New("receiveMetered", SettingsPage.Exchange, "\uE704", "ReceiveMetered", words: "size limit receive files ask 크기 용량 묻지 않고 받기"),
        FilesFolder = New("filesFolder", SettingsPage.Exchange, "\uE8B7", "FilesFolder", "FilesFolderInfo", "folder download 폴더 다운로드"),

        Storage = New("storage", SettingsPage.Keeping, "", "Storage_Title", words: "space size delete received files clips pinned 용량 비우기 클립 고정"),
        Earlier = New("earlier", SettingsPage.Keeping, "", "HistoryGet", "HistoryGetInfo", "whole import 전체 기록 가져오기"),
        RetentionText = New("retentionText", SettingsPage.Keeping, "\uE81C", "RetentionText", "Hist_KeepBody", "days delete retention 기간 삭제"),
        RetentionImages = New("retentionImages", SettingsPage.Keeping, "\uE91B", "RetentionImages", words: "days delete retention 기간 삭제"),
        Sorting = New("sorting", SettingsPage.Keeping, "", "SortingTitle", "SortingInfo", "rule filter sort 규칙 분류 정리 자동"),
        SearchImages = New("searchImages", SettingsPage.Keeping, "\uE721", "SettingImageSearch", "SettingImageSearchInfo", "ocr 인식"),
        Backup = New("backup", SettingsPage.Keeping, "\uE777", "BackupFile", "BackupInfo", "restore export import 복원 내보내기 가져오기"),
        Clear = New("clear", SettingsPage.Keeping, "\uE74D", "Hist_Clear", "Hist_ClearBody", "delete 삭제"),

        Sensitive = New("sensitive", SettingsPage.Privacy, "\uED1A", "Detect_Title", "Detect_Body", "password token 비밀번호 토큰"),
        ClearSensitive = New("clearSensitive", SettingsPage.Privacy, "\uE75C", "SettingClearSensitive", "SettingClearSensitiveInfo"),
        HideInCapture = New("hideInCapture", SettingsPage.Privacy, "\uE7F4", "SettingHideCapture", "SettingHideCaptureInfo", "zoom teams 줌 캡처"),
        AppLock = New("appLock", SettingsPage.Privacy, "\uE72E", "Lock_Title", "Lock_Body", "windows hello pin fingerprint 지문 얼굴 암호 잠금"),
        LockAfter = New("lockAfter", SettingsPage.Privacy, "\uE823", "Lock_After"),
        Ignored = New("ignored", SettingsPage.Privacy, "", "Priv_Ignore", words: "exclude 제외 1password 암호 관리자"),
        Private = New("private", SettingsPage.Privacy, "\uE8D7", "Priv_Skip", "Priv_SkipBody", "password manager 암호 관리자"),
        Encryption = New("encryption", SettingsPage.Privacy, "\uE72E", "Onb_E2eTitle", "Priv_EncryptionBody", "security server 보안 서버"),

        HistoryKeys = New("historyKeys", SettingsPage.Keys, "\uE765", "Gen_Shortcut", words: "hotkey hold next 핫키 누른 채 다음 항목"),
        QueueKeys = New("queueKeys", SettingsPage.Keys, "\uE8FD", "QueueShortcut", "QueueShortcutInfo", "hotkey queue 핫키 여러 개"),
        ItemKeys = New("itemKeys", SettingsPage.Keys, "", "KeysItems", words: "shortcut hotkey 핫키"),

        AtLogin = New("atLogin", SettingsPage.General, "\uE7E8", "Gen_OpenAtLogin", "Gen_OpenAtLoginBody", "start launch 시작 부팅 자동 실행"),
        Theme = New("theme", SettingsPage.General, "\uE790", "Gen_Theme", words: "dark light color appearance 다크 모드 어둡게 밝게 색상 모양"),
        Language = New("language", SettingsPage.General, "\uF2B7", "Gen_Language", words: "language English 한국어 日本語 简体中文 繁體中文 Español Deutsch"),
        About = New("about", SettingsPage.General, "", "Page_About", words: Updates.AreHere ? "version update 버전 업데이트" : "version 버전"),
        UpdateAuto = New("updateAuto", SettingsPage.General, "\uE895", "UpdateAuto", "UpdateAutoInfo", "version automatic check 버전 자동 새 버전"),
        Licenses = New("licenses", SettingsPage.General, "\uE943", "About_OpenSource", words: "license 라이선스 오픈소스");

    public static readonly IReadOnlyList<SettingsItem> All =
    [
        Devices, Remote, Nearby, Firewall, Check, Name, Address, OwnRule, Leave, Look, Choose, CardSize, LinkPreviews, SourceApps, Pause, Images, SendFiles, PhotoLocation, CleanLinks, AutoApply,
        Toasts, OpenLinks, ReceiveFiles, ReceiveWifi, ReceiveMetered, FilesFolder, Storage, Earlier, RetentionText, RetentionImages, Sorting, SearchImages, Backup, Clear, Sensitive, ClearSensitive,
        HideInCapture, AppLock, LockAfter, Ignored, Private, Encryption, HistoryKeys, QueueKeys, ItemKeys, AtLogin, Theme, Language, About, UpdateAuto, Licenses,
    ];

    static SettingsItem New(string id, SettingsPage page, string glyph, string title, string detail = "", string words = "") =>
        new(id, page, glyph, Loc.S(title), detail.Length > 0 ? Loc.S(detail) : "", words);
}
