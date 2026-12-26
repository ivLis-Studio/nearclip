import NearclipKit
import SwiftUI

/// The header of a folder among the pinned items: a click opens and closes it (DESIGN.md §9.5).
struct FolderRow: View {
    let model: AppModel
    let state: PanelState
    let folder: PinnedFolder
    /// Its place in the selection.
    let id: String
    let fill: (RuleDraft) -> Void
    @State private var hovering = false

    var body: some View {
        let open = model.isOpen(folder.name), selected = state.selection == id, count = String(folder.items.count)
        HStack(spacing: 10) {
            HStack(spacing: 6) {
                Image(systemName: "chevron.right")
                    .font(.system(size: 9, weight: .bold))
                    .foregroundStyle(.tertiary)
                    .rotationEffect(.degrees(open ? 90 : 0))
                Image(systemName: "folder.fill")
                    .font(.system(size: 13))
                    .foregroundStyle(Brand.iris)
            }
            .frame(width: 36)
            Text(verbatim: folder.name)
                .font(.system(size: 13, weight: .medium))
                .lineLimit(1)
                .truncationMode(.middle)
            Spacer(minLength: 4)
            if hovering || selected {
                Menu { menu } label: { Image(systemName: "ellipsis").frame(width: 18, height: 18).contentShape(Rectangle()) }
                    .menuStyle(.button)
                    .buttonStyle(.borderless)
                    .menuIndicator(.hidden)
                    .fixedSize()
                    .help(Text("More"))
            }
            Text(verbatim: count)
                .font(.system(size: 11, design: .rounded).monospacedDigit())
                .foregroundStyle(.secondary)
        }
        .padding(.horizontal, 8)
        .frame(height: 32)
        .background(
            RoundedRectangle(cornerRadius: 8, style: .continuous)
                .fill(selected ? Brand.iris.opacity(0.15) : (hovering ? Color.primary.opacity(0.05) : Color.clear))
        )
        .contentShape(RoundedRectangle(cornerRadius: 8, style: .continuous))
        .onHover { hovering = $0 }
        .onTapGesture(perform: toggle)
        .contextMenu { menu }
        .accessibilityElement(children: .ignore)
        .accessibilityLabel(open ? Text("Folder \(folder.name), items: \(count), open") : Text("Folder \(folder.name), items: \(count), closed"))
        .accessibilityAddTraits(.isButton)
        .accessibilityAction(.default, toggle)
        .accessibilityActions { menu }
        .accessibilityIdentifier("folder.header")
    }

    private var menu: some View { FolderActions(model: model, name: folder.name, fill: fill) { state.naming = .rename(folder.name) } }

    private func toggle() {
        state.selection = id
        withAnimation(.easeOut(duration: 0.15)) { model.setOpen(folder.name, !model.isOpen(folder.name)) }
    }
}

/// The name of a new folder, or another one for a folder, in a dialog over the list. The system's own would take the keys from
/// the panel, which closes then.
struct FolderNameEditor: View {
    let model: AppModel
    let naming: FolderNaming
    /// The items are in the folder now.
    var saved: () -> Void
    var onClose: () -> Void
    @State private var name = ""
    @FocusState private var focused: Bool

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text("Folder name")
                .font(.headline)
            TextField("Folder name", text: $name, prompt: Text(verbatim: ""))
                .textFieldStyle(.roundedBorder)
                .focused($focused)
                .onSubmit(save)
                .accessibilityIdentifier("folder.name")
            HStack {
                Spacer()
                Button("Cancel", action: onClose)
                Button("Save", action: save)
                    .buttonStyle(.borderedProminent)
                    .tint(Brand.irisFill)
                    .disabled(GroupRules.folderName(name).isEmpty)
                    .accessibilityIdentifier("folder.save")
            }
        }
        .padding(16)
        .onAppear {
            name = naming.name
            focused = true
        }
    }

    private func save() {
        guard !GroupRules.folderName(name).isEmpty else { return }
        naming.save(name, in: model)
        if case .new = naming { saved() }
        onClose()
    }
}
