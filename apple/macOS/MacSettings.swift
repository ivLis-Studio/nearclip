import Foundation
import Observation

/// What only the Mac app has to remember, in the same defaults as AppSettings.
@MainActor
@Observable
final class MacSettings {
    @ObservationIgnored private let defaults: UserDefaults

    /// The shortcut for "Paste in order"; nil when the user removed it (DESIGN.md §9.1).
    var queueKeys: KeyCombination? { didSet { save(queueKeys, "queueKeys") } }
    /// Shortcuts of pinned items (DESIGN.md §9.2).
    var itemKeys: [ItemKeys] { didSet { save(itemKeys, "itemKeys") } }
    /// Where the card of "Paste in order" is, as parts of the free space on its screen: (1, 0) is the bottom right corner.
    var queuePlace: CGPoint { didSet { defaults.set([queuePlace.x, queuePlace.y], forKey: "queuePlace") } }

    init(defaults: UserDefaults) {
        self.defaults = defaults
        queueKeys = defaults.object(forKey: "queueKeys") == nil ? .queueDefault : Self.load("queueKeys", from: defaults)
        itemKeys = Self.load("itemKeys", from: defaults) ?? []
        let place = defaults.array(forKey: "queuePlace") as? [Double] ?? []
        queuePlace = place.count == 2 ? CGPoint(x: min(max(place[0], 0), 1), y: min(max(place[1], 0), 1)) : CGPoint(x: 1, y: 0)
    }

    /// Nothing is stored as empty data, which is something else than a setting that was never touched.
    private func save(_ value: (some Encodable)?, _ key: String) {
        defaults.set(value.flatMap { try? JSONEncoder().encode($0) } ?? Data(), forKey: key)
    }

    private static func load<T: Decodable>(_ key: String, from defaults: UserDefaults) -> T? {
        defaults.data(forKey: key).flatMap { try? JSONDecoder().decode(T.self, from: $0) }
    }
}
