import NearclipKit
import SwiftUI

/// Pinned items in one folder (DESIGN.md §9.5).
struct PinnedFolder: Identifiable, Equatable {
    var name: String
    var items: [ClipItem]
    var id: String { name }
}

extension AppModel {
    /// Pinned items as the history shows them: the ones without a folder, then the folders by name.
    func byFolder(_ items: [ClipItem]) -> (loose: [ClipItem], folders: [PinnedFolder]) {
        let groups = Dictionary(grouping: items) { $0.folder ?? "" }
        let names = groups.keys.filter { !$0.isEmpty }.sorted { $0.localizedStandardCompare($1) == .orderedAscending }
        return (groups[""] ?? [], names.map { PinnedFolder(name: $0, items: groups[$0] ?? []) })
    }
}

/// A folder that is being named: a new one for some items, or one that gets another name.
enum FolderNaming: Identifiable, Equatable {
    case new([ClipItem])
    case rename(String)

    var id: String {
        switch self {
        case .new(let items): return "new " + items.map(\.id).joined()
        case .rename(let name): return "rename " + name
        }
    }

    var title: LocalizedStringKey { if case .new = self { return "New folder…" } else { return "Rename folder…" } }
    var name: String { if case .rename(let name) = self { return name } else { return "" } }

    @MainActor
    func save(_ name: String, in model: AppModel) {
        switch self {
        case .new(let items): model.move(items, to: name)
        case .rename(let old): model.renameFolder(old, to: name)
        }
    }
}

/// "Move to folder" with the folders there are, for pinned items and for a selection.
struct FolderMenu: View {
    let model: AppModel
    let items: [ClipItem]
    var newFolder: ([ClipItem]) -> Void
    /// The items went to a folder that was there already.
    var moved: () -> Void = {}

    var body: some View {
        Menu("Move to folder", systemImage: "folder") {
            FolderChoices(names: model.folders, chosen: Set(items.map { $0.pinned ? $0.folder ?? "" : nil }).onlyOne) {
                model.move(items, to: $0)
                moved()
            }
            Divider()
            Button("New folder…", systemImage: "folder.badge.plus") { newFolder(items) }
        }
    }
}

/// "No folder" and the folders, with a check mark at the one that applies.
struct FolderChoices: View {
    let names: [String]
    /// Empty for no folder; nil when none of them applies to everything.
    let chosen: String?
    var choose: (String) -> Void

    var body: some View {
        ForEach([""] + names, id: \.self) { name in
            Toggle(isOn: Binding(get: { chosen == name }, set: { _ in choose(name) })) {
                if name.isEmpty { Text("No folder") } else { Text(verbatim: name) }
            }
        }
    }
}

private extension Set where Element == String? {
    var onlyOne: String? { count == 1 ? first ?? nil : nil }
}

/// What a folder's header offers.
struct FolderActions: View {
    let model: AppModel
    let name: String
    /// Opens the rule that fills the folder, or a new one (DESIGN.md §11.4).
    var fill: (RuleDraft) -> Void
    var rename: () -> Void

    var body: some View {
        Button("Fill automatically…", systemImage: "wand.and.stars") { fill(model.draft(for: name)) }
        Button("Rename folder…", systemImage: "pencil", action: rename)
        Button(role: .destructive) { model.deleteFolder(name) } label: {
            Label("Delete folder", systemImage: "trash")
            Text("Its items stay pinned.")
        }
    }
}
