import NearclipKit
import SwiftUI

/// The keywords of an item (DESIGN.md §10.1). What is still in the field counts too, however the sheet is closed.
struct KeywordsSheet: View {
    let model: AppModel
    @Bindable var draft: KeywordDraft
    @Environment(\.dismiss) private var dismiss
    @FocusState private var isTyping: Bool

    var body: some View {
        NavigationStack {
            Form {
                Section {
                    HStack(spacing: 12) {
                        TextField(draft.isFull ? draft.fullNote : String(localized: "New keyword"), text: $draft.text)
                            .focused($isTyping)
                            .submitLabel(.done)
                            .disabled(draft.isFull)
                            .onSubmit(submit)
                            .onChange(of: draft.text) { draft.addAtComma() }
                            .accessibilityIdentifier("keywords.field")
                        Button("Add") { draft.add() }
                            .fontWeight(.semibold)
                            .disabled(draft.isEmpty)
                            .accessibilityIdentifier("keywords.add")
                    }
                    if !draft.words.isEmpty {
                        WrappingRow(spacing: 8) { KeywordChips(draft: draft) }
                            .font(.callout)
                            .padding(.vertical, 2)
                    }
                } header: {
                    Text(verbatim: model.shortTitle(draft.item)).font(.subheadline).lineLimit(1).textCase(nil)
                } footer: {
                    Text("Search finds the item by these words too, on all your devices. It gets pinned so that it isn’t deleted over time.")
                }
            }
            .navigationTitle("Keywords")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar { ToolbarItem(placement: .confirmationAction) { Button("Done") { dismiss() }.accessibilityIdentifier("sheet.done") } }
        }
        .onAppear { isTyping = true }
        .onDisappear { draft.add() }
    }

    /// The key of the keyboard adds what was typed, and in an empty field it closes the sheet.
    private func submit() {
        if draft.isEmpty { return dismiss() }
        draft.add()
        isTyping = true
    }
}
