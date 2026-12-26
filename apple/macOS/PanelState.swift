import NearclipKit
import SwiftUI

/// What the history shows, as a popup or along the bottom of the screen (DESIGN.md §4.4, §10.4).
@MainActor
@Observable
final class PanelState {
    /// Along the bottom of the screen: one row of cards, newest first.
    var isBar = false
    /// The window is up, or on its way there.
    var isUp = false
    /// What the search field holds. SwiftUI passes a syllable of Korean on only when the next one begins.
    var query = "" { didSet { typed = query } }
    /// What can be read in the search field, with the syllable that is still being put together. This is what is looked for (DESIGN.md §10.2).
    var typed = "" { didSet { if typed != oldValue { startOver() } } }
    var filter: HistoryFilter = .all { didSet { folder = nil; startOver() } }
    /// A folder that shows in place of a filter (DESIGN.md §10.4, §12.1).
    var folder: String? { didSet { startOver() } }
    var selection: String?
    /// Goes up with every other list: its first item gets selected then, unless the way to an item led to it.
    private(set) var lists = 0
    @ObservationIgnored private var isPlaced = false
    /// The filters by kind, device and date that the list is for.
    @ObservationIgnored private var scope = HistoryScope()
    /// The selection was moved with the arrow keys after the last typing: Space belongs to the list then.
    var isBrowsing = false
    /// So many rows or cards are made. There are more of them when the last one is reached (DESIGN.md §11.2).
    private(set) var room = HistoryList.firstRoom
    /// The whole history shows, with an item that was found in the middle (DESIGN.md §11.7).
    private(set) var around: FoundBefore?
    /// This item is lit up for a moment.
    private(set) var glowing: String?
    /// Neither a click elsewhere nor choosing something closes the window (DESIGN.md §11.6).
    var staysOpen = false
    /// Bumped to put the cursor into the search field.
    var focusToken = 0
    /// Bumped whenever the panel opens so permission banners re-check the system state.
    var openToken = 0
    /// "New snippet" or Edit, shown over the list (DESIGN.md §7.1).
    var snippetEditor: SnippetEditing?
    /// Items picked for "Copy together" or Delete, in the order they were picked; nil while not selecting (DESIGN.md §8.2).
    private(set) var picked: [String]?
    /// Text shown as a QR code over the list (DESIGN.md §8.1).
    var qrText: String?
    /// The item that gets a shortcut, in a dialog over the list (DESIGN.md §9.2).
    var shortcutItem: ClipItem?
    /// The folder that is being named, in a dialog over the list (DESIGN.md §9.5).
    var naming: FolderNaming?
    /// The item whose keywords are being changed, in place of the search field and the filters (DESIGN.md §10.1).
    var keywords: KeywordDraft?
    /// What the chosen item says while the window goes away (DESIGN.md §10.5).
    var said: Said?
    /// The keys of the shortcut are still down, and letting go of them chooses the selected item (DESIGN.md §12.5).
    var willChoose = false
    /// The row or card that is being dragged.
    var dragged: String?
    /// How far the wheel of a mouse has turned, for the row of cards.
    var wheel: CGFloat = 0
    /// The filters and folders above them, when there are more than there is room for.
    @ObservationIgnored let folderLine = RowScroller()

    struct Said: Equatable {
        var id: String
        /// How to go on when it was only copied.
        var detail: String?
    }

    /// Something over the list has the keys.
    var hasDialog: Bool { snippetEditor != nil || shortcutItem != nil || naming != nil }

    func closeDialog() { (snippetEditor, shortcutItem, naming) = (nil, nil, nil) }

    /// Everything the last visit left behind.
    func reset() {
        query = ""
        filter = .all
        (isBrowsing, staysOpen, willChoose) = (false, false, false)
        (qrText, keywords, said, dragged) = (nil, nil, nil, nil)
        closeDialog()
        endPicking()
        startOver()
    }

    private func startOver() {
        (room, around, isPlaced) = (HistoryList.firstRoom, nil, false)
        lists += 1
    }

    /// The list is another one now.
    func selectFirst(_ model: AppModel) {
        if !isPlaced { selection = flat(model).first?.id }
        isPlaced = false
    }

    /// The user has chosen other filters, here or in a menu.
    func follow(_ scope: HistoryScope) {
        guard scope != self.scope else { return }
        self.scope = scope
        startOver()
    }

    enum SnippetEditing: Equatable {
        case new
        case edit(ClipItem)
    }

    /// What the list depends on. The same one is asked for many times while it is drawn and while a key is handled.
    private struct Key: Hashable {
        var version: Int, arrivals: Int, question: HistoryFinder.Question, folder: String?, isBar: Bool, room: Int, around: FoundBefore?, closed: Set<String>, day: Int64
    }
    @ObservationIgnored private var known: (key: Key, shown: HistoryList)?

    /// The list, or the cards along the bottom, as far as they are made.
    func shown(_ model: AppModel) -> HistoryList {
        let now = nowMs(), items = found(model)
        let key = Key(version: model.version, arrivals: model.finder.arrivals, question: HistoryFinder.Question(filter: filter, query: typed, scope: model.scope), folder: folder, isBar: isBar, room: room,
                      around: around, closed: model.settings.closedFolders, day: HistoryDay.of(now).lowerBound)
        // A verification code can be over at any moment.
        let isSteady = model.firstEnd.map { $0 > now } ?? true
        if isSteady, let known, known.key == key { return known.shown }
        let made = make(items, room, model)
        known = isSteady ? (key, made) : nil
        return made
    }

    func flat(_ model: AppModel) -> [ClipItem] { shown(model).flat }
    /// Everything that fits, also what is not made yet.
    func all(_ model: AppModel) -> [ClipItem] { make(found(model), .max, model).flat }
    /// The end of the list is in sight.
    func makeMore() { room += HistoryList.moreRoom }

    private func found(_ model: AppModel) -> [ClipItem] {
        if around != nil { return model.items }
        return model.items(filter: folder == nil ? filter : .pinned, query: typed)
    }

    /// Pinned items stand at their time, and by folder where only they show (DESIGN.md §12.1).
    private func make(_ items: [ClipItem], _ room: Int, _ model: AppModel) -> HistoryList {
        let items = folder.map { name in items.filter { $0.folder == name } } ?? items
        let isByFolder = filter == .pinned && folder == nil && typed.isEmpty && around == nil
        if isBar, isByFolder {
            let pinned = model.byFolder(items)
            return HistoryList(pinned.loose + pinned.folders.flatMap(\.items), .plain(""), onlyPinned: true, room: room, of: model)
        }
        return HistoryList(items, isByFolder ? .usual : isBar ? .plain("") : order, onlyPinned: isByFolder, room: room, of: model)
    }

    private var order: HistoryList.Order {
        // A search shows every match, also in folders that are closed.
        if around == nil, !typed.isEmpty { return .plain(filter == .pinned ? String(localized: "Pinned") : String(localized: "Results")) }
        return around == nil ? folder.map { .plain($0) } ?? .days : .days
    }

    /// The last item has left the folder that shows: everything does then, whatever filter the keys came by on their way to it.
    func follow(_ folders: [String]) { if let folder, !folders.contains(folder) { filter = .all } }
    /// The folder that shows has another name now.
    func follow(_ naming: FolderNaming, _ name: String) { if case .rename(let old) = naming, folder == old { folder = GroupRules.folderName(name) } }

    // MARK: Around an item (DESIGN.md §11.7)

    /// Something keeps the rest of the history away.
    func isNarrowed(_ model: AppModel) -> Bool { !typed.isEmpty || filter != .all || folder != nil || model.scope.isActive }

    /// The whole history, with this item in the middle.
    func showAround(_ item: ClipItem, _ model: AppModel) {
        let back = FoundBefore(query: typed, filter: filter, folder: folder, scope: model.scope, item: item.id, room: room)
        guard let place = model.place(of: item) else { return }
        query = ""
        filter = .all
        model.scope = HistoryScope()
        go(to: model.items[place].id, in: model)
        (around, room) = (back, place + HistoryList.firstRoom)
        glowing = selection
        DispatchQueue.main.asyncAfter(deadline: .now() + 1.2) { [weak self] in withAnimation(.easeOut(duration: 0.5)) { self?.glowing = nil } }
    }

    /// Back to what was found.
    func endAround(_ model: AppModel) {
        guard let back = around else { return }
        query = back.query
        filter = back.filter
        folder = back.folder
        model.scope = back.scope
        go(to: back.item, in: model)
        room = back.room
    }

    private func go(to item: String?, in model: AppModel) {
        (selection, isPlaced, isBrowsing, scope) = (item, true, true, model.scope)
    }

    // MARK: Filters and folders in one line

    /// The next filter or folder, or the one before.
    func changePlace(_ by: Int, _ model: AppModel) {
        let filters = HistoryFilter.allCases, folders = model.folders
        let now = folder.flatMap(folders.firstIndex).map { $0 + filters.count } ?? filters.firstIndex(of: filter) ?? 0
        let next = min(max(now + by, 0), filters.count + folders.count - 1)
        if next < filters.count { filter = filters[next] } else { folder = folders[next - filters.count] }
    }

    // MARK: Folders between the rows

    /// The folder whose header is selected.
    func selectedFolder(_ model: AppModel) -> String? { model.folders.first { HistoryList.stop($0) == selection } }

    /// From a row to the header of its folder; false when it is in none.
    func selectFolder(ofSelectedIn model: AppModel) -> Bool {
        guard let section = shown(model).sections.first(where: { $0.folder != nil && $0.items.contains { $0.id == selection } }) else { return false }
        selection = section.id
        return true
    }

    // MARK: Several items at once

    /// Which one of the picked items this is, by any of its copies: with a filter a row stands for the newest one that fits.
    func place(of item: ClipItem) -> Int? { picked?.firstIndex(where: item.ids.contains) }

    func togglePick(_ item: ClipItem, _ model: AppModel) {
        guard model.canSelect(item) else { return }
        if let i = place(of: item) { picked?.remove(at: i) } else { picked = (picked ?? []) + [item.id] }
        selection = item.id
    }

    /// Adds everything from the last picked item to this one.
    func extendPick(to item: ClipItem, _ model: AppModel) {
        let flat = flat(model), last = picked?.last ?? selection
        guard let from = flat.firstIndex(where: { item in last.map(item.ids.contains) ?? false }),
              let to = flat.firstIndex(where: { $0.id == item.id }) else { return togglePick(item, model) }
        pick(from <= to ? Array(flat[from...to]) : flat[to...from].reversed(), model)
        selection = item.id
    }

    func pick(_ items: [ClipItem], _ model: AppModel) {
        let known = Set(picked ?? [])
        picked = (picked ?? []) + items.filter { model.canSelect($0) && !$0.ids.contains(where: known.contains) }.map(\.id)
    }

    func endPicking() { picked = nil }

    /// The picked items that are still in the history, in the order they were picked.
    func pickedItems(_ model: AppModel) -> [ClipItem] {
        guard let picked else { return [] }
        let wanted = Set(picked)
        var items: [String: ClipItem] = [:]
        for item in model.items { for id in item.ids where wanted.contains(id) { items[id] = item } }
        return picked.compactMap { items[$0] }.filter(model.canSelect)
    }
}

struct PanelActions {
    var menu: ClipMenuActions
    /// What the user does with an item as a rule, copying or pasting it. `other`: this once the other one (DESIGN.md §10.5).
    var choose: (ClipItem, _ other: Bool) -> Void
    var copyTogether: () -> Void
    /// Starts "Paste in order" with the picked items, or with an empty list; ends it when it is on.
    var pasteInOrder: ([ClipItem]) -> Void
    var toggleQueue: () -> Void
    /// Opens the rule of a folder in the settings (DESIGN.md §11.4).
    var fill: (RuleDraft) -> Void
    var addDevice: () -> Void
    var transfers: () -> Void
    var settings: (SettingsPage) -> Void
    var close: () -> Void
    /// A card left the row along the bottom, or was let go again. Whether somebody took it; nil when the system does not say.
    var endDrag: (_ taken: Bool?) -> Void
    /// Ends the keywords editor, with what is still in its field.
    var closeKeywords: () -> Void
}

/// A click on an item chooses it. ⌘-click picks items and ⇧-click extends the choice, and once something is picked every click picks
/// (DESIGN.md §8.2). With ⌥ it is the other one of copying and pasting.
@MainActor
func clicked(_ item: ClipItem, _ state: PanelState, _ model: AppModel, _ actions: PanelActions) {
    let flags = NSEvent.modifierFlags
    if flags.contains(.shift) {
        state.extendPick(to: item, model)
    } else if flags.contains(.command) || state.picked != nil {
        state.togglePick(item, model)
    } else {
        actions.choose(item, flags.contains(.option))
    }
}
