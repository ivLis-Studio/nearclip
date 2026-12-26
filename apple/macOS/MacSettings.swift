import Foundation
import NearclipKit
import Observation

/// What only the Mac app has to remember, in the same defaults as AppSettings.
@MainActor
@Observable
final class MacSettings {
    @ObservationIgnored private let defaults: UserDefaults

    /// How the history opens (DESIGN.md §10.4).
    enum Look: String { case popup, bar }
    var look: Look { didSet { defaults.set(look.rawValue, forKey: "look") } }
    /// The height of the history along the bottom of the screen with large cards, and whether they are single lines.
    var barHeight: CGFloat { didSet { defaults.set(barHeight, forKey: "barHeight") } }
    var smallCards: Bool { didSet { defaults.set(smallCards, forKey: "smallCards") } }
    static let barHeights: ClosedRange<CGFloat> = 280...440
    /// The shortcut for "Paste in order"; nil when the user removed it (DESIGN.md §9.1).
    var queueKeys: KeyCombination? { didSet { save(queueKeys, "queueKeys") } }
    /// Shortcuts of pinned items (DESIGN.md §9.2).
    var itemKeys: [ItemKeys] { didSet { save(itemKeys, "itemKeys") } }
    /// Where the card of "Paste in order" is, as parts of the free space on its screen: (1, 0) is the bottom right corner.
    var queuePlace: CGPoint { didSet { defaults.set([queuePlace.x, queuePlace.y], forKey: "queuePlace") } }

    // Updates of the direct download (DESIGN.md §12.3). Nobody ever sets these in the edition from the App Store.
    var looksForUpdates: Bool { didSet { defaults.set(looksForUpdates, forKey: "looksForUpdates") } }
    /// What the last look found, when it was.
    var release: AppRelease? { didSet { save(release, "release") } }
    @ObservationIgnored var lastLook: Date { didSet { defaults.set(lastLook, forKey: "lastLook") } }
    /// The version that this app has made way for.
    @ObservationIgnored var updatedTo: String? { didSet { defaults.set(updatedTo, forKey: "updatedTo") } }
    /// Newer than this one. The gear and the page General have a dot then.
    var newVersion: String? { release.flatMap { release in AppVersion(MacSystem.appVersion).map { release.version > $0 } == true ? release.version.description : nil } }

    init(defaults: UserDefaults) {
        self.defaults = defaults
        look = defaults.string(forKey: "look").flatMap(Look.init) ?? .popup
        let height = defaults.object(forKey: "barHeight") as? Double ?? 344
        barHeight = min(max(height, Self.barHeights.lowerBound), Self.barHeights.upperBound)
        smallCards = defaults.bool(forKey: "smallCards")
        queueKeys = defaults.object(forKey: "queueKeys") == nil ? .queueDefault : Self.load("queueKeys", from: defaults)
        itemKeys = Self.load("itemKeys", from: defaults) ?? []
        let place = defaults.array(forKey: "queuePlace") as? [Double] ?? []
        queuePlace = place.count == 2 ? CGPoint(x: min(max(place[0], 0), 1), y: min(max(place[1], 0), 1)) : CGPoint(x: 1, y: 0)
        looksForUpdates = defaults.object(forKey: "looksForUpdates") as? Bool ?? true
        release = Self.load("release", from: defaults)
        lastLook = defaults.object(forKey: "lastLook") as? Date ?? .distantPast
        updatedTo = defaults.string(forKey: "updatedTo")
    }

    /// Nothing is stored as empty data, which is something else than a setting that was never touched.
    private func save(_ value: (some Encodable)?, _ key: String) {
        defaults.set(value.flatMap { try? JSONEncoder().encode($0) } ?? Data(), forKey: key)
    }

    private static func load<T: Decodable>(_ key: String, from defaults: UserDefaults) -> T? {
        defaults.data(forKey: key).flatMap { try? JSONDecoder().decode(T.self, from: $0) }
    }
}
