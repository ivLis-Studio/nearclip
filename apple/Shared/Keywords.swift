import NearclipKit
import SwiftUI

/// The keywords of an item while they are being changed (DESIGN.md §10.1). Every change is saved at once.
@MainActor
@Observable
final class KeywordDraft: Identifiable {
    let item: ClipItem
    @ObservationIgnored private let model: AppModel
    private(set) var words: [String]
    /// What is typed for the next one. A comma ends it as well.
    var text = "" { didSet { if text.contains(where: Self.commas.contains) { add() } } }

    private static let commas: Set<Character> = [",", "，", "、"]
    static func split(_ text: String) -> [String] { text.split(whereSeparator: commas.contains).map(String.init) }
    /// As the field of the snippet editor shows them.
    static func joined(_ words: [String]) -> String { words.joined(separator: ", ") }

    init(_ item: ClipItem, in model: AppModel) {
        self.item = item
        self.model = model
        words = item.keywords
    }

    var isFull: Bool { words.count >= HistorySearch.mostKeywords }
    var isEmpty: Bool { text.allSatisfy(\.isWhitespace) }
    /// What the field says while nothing is typed.
    var fullNote: String { String(localized: "Up to \(String(HistorySearch.mostKeywords)) keywords per item") }

    /// What was typed becomes a keyword, also when the editor closes.
    func add() {
        let all = HistorySearch.cleanKeywords(words + Self.split(text))
        text = ""
        if all != words { keep(all) }
    }

    func remove(_ word: String) { keep(words.filter { $0 != word }) }

    private func keep(_ all: [String]) {
        withAnimation(.snappy(duration: 0.2)) { words = all }
        model.setKeywords(item, all)
    }
}

extension AppModel {
    /// An item in a few words.
    func shortTitle(_ item: ClipItem) -> String {
        let sc = item.clip
        switch ClipContent.of(sc.clip) {
        case .image: return String(localized: "Image")
        case .link(let url): return sc.title ?? url.host() ?? url.absoluteString
        case .color(let text): return Format.colorTitle(text)
        case .text(let text): return Format.preview(text, maxLines: 1)
        }
    }
}

/// "#account". Filled when it is what was looked for, so that it is clear why the item is there.
struct KeywordLabel: View {
    let word: String
    var isFound = false

    var body: some View {
        Text(verbatim: "#" + word)
            .fontWeight(.semibold)
            .foregroundStyle(isFound ? AnyShapeStyle(.white) : AnyShapeStyle(Brand.iris))
            .padding(.horizontal, isFound ? 5 : 0)
            .background(Capsule().fill(isFound ? Brand.irisFill : .clear))
            .lineLimit(1)
    }
}

/// Some of the keywords of an item, the ones that were looked for first, and how many more there are.
struct KeywordLabels: View {
    let words: [String]
    /// The search they are shown in; empty for none.
    var query = ""
    let count: Int

    var body: some View {
        let search = HistorySearch(query)
        let found = words.filter(search.finds)
        ForEach((found + words.filter { !found.contains($0) }).prefix(count), id: \.self) { KeywordLabel(word: $0, isFound: found.contains($0)) }
        if words.count > count { Text(verbatim: "+\(words.count - count)").foregroundStyle(Brand.iris) }
    }
}

/// The keywords in an editor, each with a button that takes it away. A finger needs all of it for that.
struct KeywordChips: View {
    let draft: KeywordDraft

    var body: some View {
        ForEach(draft.words, id: \.self) { word in
            #if os(iOS)
            Button { draft.remove(word) } label: { chip(word) { cross.opacity(0.7) } }
                .buttonStyle(.plain)
                .accessibilityLabel(Text("Remove keyword \(word)"))
            #else
            chip(word) {
                Button { draft.remove(word) } label: { cross.contentShape(Rectangle()) }
                    .buttonStyle(.plain)
                    .opacity(0.7)
                    .accessibilityLabel(Text("Remove keyword \(word)"))
            }
            #endif
        }
    }

    private var cross: some View { Image(systemName: "xmark").imageScale(.small).fontWeight(.bold).padding(4) }

    private func chip(_ word: String, @ViewBuilder ending: () -> some View) -> some View {
        HStack(spacing: 4) {
            Text(verbatim: "#" + word).fontWeight(.semibold)
            ending()
        }
        .lineLimit(1)
        .foregroundStyle(Brand.iris)
        .padding(.leading, 10)
        .padding(.trailing, 4)
        .padding(.vertical, 3)
        .background(Capsule().fill(Brand.iris.opacity(0.14)))
        .transition(.scale(scale: 0.8).combined(with: .opacity))
    }
}
