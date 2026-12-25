import Foundation

enum Wire {
    static let maxFrame = 17_825_792
    static let chunkSize = 1_048_576
    static let maxText = 4 * 1_048_576
    static let maxImage = 32 * 1_048_576
    static let maxCatchUpImage = 16 * 1_048_576
    /// `html` in UTF-8 and decoded `rtf` (PROTOCOL.md §12.5).
    static let maxFormat = 2 * 1_048_576
    /// Clamp for elapsed times on the wire (§6.1, §12.1).
    static let maxAge: Int64 = 30 * 86_400_000
    /// The same between devices that compare all of their history (§16.3).
    static let maxAgeOfHistory: Int64 = 3_650 * 86_400_000
    /// The latest time of a change that is taken from another device or a file: the largest whole number that every platform reads
    /// from JSON as it is.
    static let maxTime: Int64 = (1 << 53) - 1
    static let typeJSON: UInt8 = 0x01
    static let typeChunk: UInt8 = 0x02
    static let serviceType = "_nearclip._tcp"
    static let defaultPort: UInt16 = 45821

    static let encoder: JSONEncoder = {
        let e = JSONEncoder()
        e.outputFormatting = [.withoutEscapingSlashes]
        return e
    }()
    static let decoder = JSONDecoder()

    static func jsonBytes(_ object: [String: Any]) -> Data {
        (try? JSONSerialization.data(withJSONObject: object, options: [.withoutEscapingSlashes])) ?? Data("{}".utf8)
    }

    static func type(of json: Data) -> String? {
        struct T: Decodable { let t: String }
        return try? decoder.decode(T.self, from: json).t
    }

    /// Whether the time of a change counts: of a pin, a folder, a rule or a member record (PROTOCOL.md §0).
    static func isTime(_ ts: Int64) -> Bool { (1...maxTime).contains(ts) }
}

/// A deletion; `back`: the clip was taken back (§16.8).
struct IdTs: Codable, Hashable { var id: String; var ts: Int64; var back: Bool? = nil }
struct GroupWire: Codable { var id: String; var key: String }

/// `proof`: shows who the sender is; `gt`: the tag of its current key, when this session uses an old one; `moved`: that is the key of another group (§16.2).
struct WelcomeMsg: Codable { var t = "welcome"; var device: MemberRecord; var members: [MemberRecord]?; var addrs: [Endpoint]?; var features: [String]? = ["policy1", "rekey1", "file1", "filewindow1", "freshhistory1", "clipreceipt1", "clear1", "receipt2", "pin1", "fileclip1", "merge1", "open1", "status1", "imgtext1", "folder1", "title1", "rules1", "keyword1", "linkpic1", "identity1", "days1", "autofolder1"]; var proof: String? = nil; var gt: String? = nil; var moved: Bool? = nil }
struct ByeMsg: Codable { var t = "bye"; var reason: String? }
struct ErrorMsg: Codable { var t = "error"; var code: String?; var msg: String? }
/// Pin state of a clip (§12.4).
struct PinState: Codable, Hashable { var pinned: Bool; var ts: Int64 }
/// The folder of a clip, empty for none (§14.3).
struct FolderState: Codable, Hashable { var name: String; var ts: Int64 }
/// The keywords of a clip (§15.2).
struct KeywordState: Codable, Hashable { var words: [String]; var ts: Int64 }
struct ClipMsg: Codable { var t = "clip"; var live: Bool?; var clip: Clip; var ageMs: Int64?; var pin: PinState? = nil; var folder: FolderState? = nil; var keywords: KeywordState? = nil }
/// `refused`: the recipient did not store the clip because of its own settings (§12.3).
struct ClipReceiptMsg: Codable { var t = "clip_receipt"; var id: String; var refused: String? = nil }
/// An inventory entry; `ageMs` for `clear1` peers, `pinned`/`pinTs` for `pin1` peers (§12.2, §12.4), `txt` for `imgtext1` peers
/// on images that were read, false when nothing was found (§13.4), `k`: `image` on images (§14.1), `folder`/`folderTs` for
/// `folder1` peers (§14.3), `ttl` on links with a title for `title1` peers (§14.4), `words`/`wordsTs` for
/// `keyword1` peers (§15.2), `pic` on links with a picture for `linkpic1` peers (§15.3).
struct InvEntry: Codable, Hashable {
    var id: String
    var ts: Int64
    var ageMs: Int64? = nil
    var pinned: Bool? = nil
    var pinTs: Int64? = nil
    var txt: Bool? = nil
    var k: String? = nil
    var folder: String? = nil
    var folderTs: Int64? = nil
    var ttl: Bool? = nil
    var words: [String]? = nil
    var wordsTs: Int64? = nil
    var pic: Bool? = nil
}
struct ClearRef: Codable, Hashable { var id: String; var ageMs: Int64? }
/// `all`: what the sender has in all, for `days1` peers (§16.3).
struct InvMsg: Codable { var t = "inv"; var clips: [InvEntry]?; var dels: [IdTs]?; var clear: ClearRef? = nil; var all: String? = nil }
/// Asks for the days of a history, or for what is in some of them, and the answers (§16.3).
struct WantDaysMsg: Codable { var t = "want_days"; var list: [Int64]? = nil }
struct DaysMsg: Codable { var t = "days"; var items: [DayDigest]? }
struct DayMsg: Codable { var t = "day"; var d: Int64; var clips: [InvEntry]?; var last: Bool? = nil }
/// Everything of the request with this mark was sent (§16.3).
struct WantedMsg: Codable { var t = "wanted"; var mark: Int }
/// Clear history on every device (§12.2).
struct ClearMsg: Codable { var t = "clear"; var id: String; var ageMs: Int64? }
struct PinItem: Codable, Hashable { var id: String; var pinned: Bool; var ts: Int64 }
struct PinMsg: Codable { var t = "pin"; var items: [PinItem]? }
struct WantMsg: Codable { var t = "want"; var ids: [String]?; var mark: Int? = nil }
struct DelMsg: Codable { var t = "del"; var items: [IdTs]? }
struct MembersMsg: Codable { var t = "members"; var members: [MemberRecord]? }
/// A live image is on its way (PROTOCOL.md §6.6); `cancel`: it will not be sent after all.
struct IncomingMsg: Codable { var t = "incoming"; var id: String; var kind: String? = nil; var cancel: Bool? = nil }
/// `pair_request` or `pair_offer`; `group` and `roster` let the other side see what the sender would lose by joining (§5.3).
struct PairRequestMsg: Codable { var t = "pair_request"; var device: MemberRecord; var group: String? = nil; var roster: [MemberRecord]? }
struct PairAcceptMsg: Codable { var t = "pair_accept"; var group: GroupWire; var device: MemberRecord; var members: [MemberRecord]? }
struct RekeyMsg: Codable { var t = "rekey"; var previous: String; var groupId: String; var key: String; var members: [MemberRecord] }
/// Asks one device to open a link, and its answer (§13.2).
struct OpenMsg: Codable { var t = "open"; var id: String; var url: String?; var ageMs: Int64? }
struct OpenResultMsg: Codable { var t = "open_result"; var id: String; var result: String? }
/// Battery level of the sender (§13.3).
struct StatusMsg: Codable { var t = "status"; var battery: Int?; var charging: Bool? }
/// Text recognized in images (§13.4).
struct ImageTextItem: Codable, Hashable { var id: String; var text: String }
struct ImageTextMsg: Codable { var t = "imgtext"; var items: [ImageTextItem]? }
/// Folders of pinned clips (§14.3).
struct FolderItem: Codable, Hashable { var id: String; var name: String; var ts: Int64 }
struct FolderMsg: Codable { var t = "folder"; var items: [FolderItem]? }
/// Titles of links (§14.4).
struct TitleItem: Codable, Hashable { var id: String; var title: String }
struct TitleMsg: Codable { var t = "title"; var items: [TitleItem]? }
/// Keywords of clips (§15.2).
struct KeywordItem: Codable, Hashable { var id: String; var words: [String]; var ts: Int64 }
struct KeywordMsg: Codable { var t = "keywords"; var items: [KeywordItem]? }
/// The picture of a link (§15.3): a JPEG, b64u.
struct LinkPictureMsg: Codable { var t = "linkpic"; var id: String; var data: String? }
/// What the devices of the group get (§14.5).
struct RulesMsg: Encodable { var t = "rules"; var items: [RuleItem] }
/// Folders that fill themselves (§16.4).
struct AutoFoldersMsg: Encodable { var t = "autofolders"; var items: [AutoFolderItem] }
struct SimpleMsg: Codable { var t: String }

