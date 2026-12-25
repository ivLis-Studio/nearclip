import NearclipKit
import SwiftUI

/// What a list of the history shows, from above and as far as there is room: making thousands of rows takes a moment, and nobody looks at all of them
/// (DESIGN.md §11.2).
struct HistoryList {
    struct Section: Identifiable {
        var id: String
        var title: String
        /// The rows under the header; none for a folder that is closed.
        var items: [ClipItem] = []
        /// Pinned items in a folder (DESIGN.md §9.5).
        var folder: PinnedFolder?
    }

    enum Order: Hashable {
        /// Pinned items by folder, then the days.
        case usual
        /// Only the days, and pinned items stand at their time.
        case days
        /// As they are, under one title.
        case plain(String)
    }

    /// So many rows are made at first, and so many more whenever the last one is reached.
    static let firstRoom = 150, moreRoom = 300

    private(set) var sections: [Section] = []
    /// There are more items than there is room for.
    private(set) var hasMore = false
    let flat: [ClipItem]
    /// When this row comes into view it is time for more, so that nobody sees the end.
    var nearEnd: String? { hasMore ? flat.dropLast(40).last?.id : nil }
    /// The rows and the headers of folders, which the arrow keys go through.
    let stops: [String]
    private var left: Int

    @MainActor
    init(_ items: [ClipItem], _ order: Order, onlyPinned: Bool, room: Int, of model: AppModel) {
        left = room
        var made = HistoryList(room)
        switch order {
        case .plain(let title):
            if !items.isEmpty { made.add(Section(id: "found", title: title), items) }
        case .days:
            made.addDays(items)
        case .usual:
            let pinned = model.byFolder(items.filter(\.pinned))
            if !pinned.loose.isEmpty || !pinned.folders.isEmpty {
                made.add(Section(id: "pinned", title: String(localized: "Pinned")), pinned.loose)
                for folder in pinned.folders { made.add(Section(id: Self.stop(folder.name), title: folder.name, folder: folder), model.isOpen(folder.name) ? folder.items : []) }
            }
            // What is in a closed folder stands at its time, too (DESIGN.md §11.4).
            let closed = onlyPinned ? [] : model.settings.closedFolders
            made.addDays(items.lazy.filter { item in !item.pinned || item.folder.map(closed.contains) == true })
        }
        (sections, hasMore) = (made.sections, made.hasMore)
        flat = sections.flatMap(\.items)
        stops = sections.flatMap { section in (section.folder == nil ? [] : [section.id]) + section.items.map(\.id) }
    }

    private init(_ room: Int) { (left, flat, stops) = (room, [], []) }

    /// The header of a folder is a stop of the arrow keys like a row, so that they can open and close it.
    static func stop(_ folder: String) -> String { "folder/" + folder }

    private mutating func add(_ section: Section, _ items: [ClipItem]) {
        guard !hasMore else { return }
        var section = section
        section.items = Array(items.prefix(left))
        hasMore = items.count > left
        left -= section.items.count
        sections.append(section)
    }

    private mutating func addDays(_ items: some Sequence<ClipItem>) {
        guard !hasMore else { return }
        var day: Range<Int64>?
        for item in items {
            guard left > 0 else {
                hasMore = true
                return
            }
            if day?.contains(item.clip.orderingTs) != true {
                day = HistoryDay.of(item.clip.orderingTs)
                let title = Format.daySection(item.clip.orderingTs)
                sections.append(Section(id: "day-" + title, title: title))
            }
            sections[sections.count - 1].items.append(item)
            left -= 1
        }
    }
}

/// What a search or the filters had found, for the way back from what was copied around one of the items (DESIGN.md §11.7).
struct FoundBefore: Hashable {
    var query: String
    var filter: HistoryFilter
    var folder: String?
    var scope: HistoryScope
    var item: String
    var room: Int
}

/// A day on this device, in the times of the items: looking up a date for each of thousands would take longer than making the list.
enum HistoryDay {
    static func of(_ ms: Int64) -> Range<Int64> {
        let calendar = Calendar.current, start = calendar.startOfDay(for: Date(timeIntervalSince1970: Double(ms) / 1000))
        let end = calendar.date(byAdding: .day, value: 1, to: start) ?? start.addingTimeInterval(86_400)
        let from = Int64(start.timeIntervalSince1970 * 1000)
        return from..<max(from + 1, Int64(end.timeIntervalSince1970 * 1000))
    }
}

extension AppModel {
    /// Where an item stands in the whole history, by any of its copies.
    func place(of item: ClipItem) -> Int? {
        let ids = Set(item.ids)
        return items.firstIndex { !ids.isDisjoint(with: $0.ids) }
    }
}
