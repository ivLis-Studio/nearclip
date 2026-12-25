import AppKit
import NearclipKit
import SwiftUI

/// A shortcut in the settings: a click records new keys, Escape leaves it as it was.
struct ShortcutRecorder: View {
    let shortcuts: Shortcuts
    let owner: Shortcuts.Owner
    /// It can be taken away.
    var isOptional = false
    @State private var recorder: KeyRecorder

    init(shortcuts: Shortcuts, owner: Shortcuts.Owner, isOptional: Bool = false) {
        self.shortcuts = shortcuts
        self.owner = owner
        self.isOptional = isOptional
        _recorder = State(initialValue: KeyRecorder(owner, shortcuts))
    }

    var body: some View {
        let keys = shortcuts.keys(of: owner)
        VStack(alignment: .trailing, spacing: 4) {
            HStack(spacing: 6) {
                if isOptional, keys != nil, !recorder.isOn {
                    Button { shortcuts.set(nil, for: owner) } label: {
                        Image(systemName: "xmark.circle.fill").foregroundStyle(.secondary)
                    }
                    .buttonStyle(.borderless)
                    .help(Text("Remove shortcut"))
                    .accessibilityLabel(Text("Remove shortcut"))
                }
                Button {
                    if recorder.isOn { recorder.stop() } else { recorder.start { shortcuts.set($0, for: owner); recorder.stop() } }
                } label: {
                    (recorder.isOn ? Text("Type a shortcut…") : keys.map { Text(verbatim: $0.text) } ?? Text("Set shortcut…"))
                        .font(.system(size: 13, weight: .medium, design: .rounded))
                        .frame(minWidth: 120)
                }
                .buttonStyle(.bordered)
                .tint(recorder.isOn ? Brand.iris : nil)
                .accessibilityLabel(Text("Shortcut"))
                .accessibilityValue(Text(verbatim: keys?.text ?? ""))
            }
            if recorder.isOn, let problem = recorder.problemText {
                Text(verbatim: problem)
                    .font(.callout)
                    .foregroundStyle(Brand.warning)
            }
        }
        .onDisappear { recorder.stop() }
    }
}

/// "Set shortcut…" on a pinned item: records the keys and says what they will do (DESIGN.md §9.2).
struct ItemShortcutEditor: View {
    let shortcuts: Shortcuts
    let item: ClipItem
    let onClose: () -> Void
    @State private var recorder: KeyRecorder

    init(shortcuts: Shortcuts, item: ClipItem, onClose: @escaping () -> Void) {
        self.shortcuts = shortcuts
        self.item = item
        self.onClose = onClose
        _recorder = State(initialValue: KeyRecorder(.item(item.id), shortcuts))
    }

    var body: some View {
        let current = shortcuts.keys(of: item)
        let shown = recorder.keys ?? current
        VStack(alignment: .leading, spacing: 12) {
            VStack(alignment: .leading, spacing: 3) {
                Text("Shortcut for this item")
                    .font(.headline)
                Text(verbatim: item.clip.clip.text.map { Format.preview($0, maxLines: 1) } ?? String(localized: "Image"))
                    .font(.callout)
                    .foregroundStyle(.secondary)
                    .lineLimit(1)
            }
            HStack(spacing: 6) {
                if let shown {
                    ForEach(Array(shown.caps.enumerated()), id: \.offset) { _, cap in
                        cap
                            .font(.system(size: 17, weight: .medium, design: .rounded))
                            .frame(minWidth: 20)
                            .padding(.horizontal, 7)
                            .frame(height: 34)
                            .background(RoundedRectangle(cornerRadius: 7, style: .continuous).fill(Color.primary.opacity(0.1)))
                    }
                } else {
                    Text("Press the keys")
                        .foregroundStyle(.secondary)
                }
            }
            .frame(maxWidth: .infinity, minHeight: 62)
            .background(RoundedRectangle(cornerRadius: 10, style: .continuous).fill(Color.primary.opacity(0.05)))
            .overlay(RoundedRectangle(cornerRadius: 10, style: .continuous).strokeBorder(recorder.problem == nil ? Brand.iris : Brand.warning, lineWidth: 1.5))
            .accessibilityElement(children: .ignore)
            .accessibilityLabel(Text("Press the keys"))
            .accessibilityValue(Text(verbatim: shown?.text ?? ""))
            Group {
                if let problem = recorder.problemText {
                    Label { Text(verbatim: problem) } icon: { Image(systemName: "exclamationmark.triangle.fill").foregroundStyle(Brand.warning) }
                } else if MacSystem.canPaste {
                    Text("Pastes this item wherever the cursor is, in any app.")
                } else {
                    Text("Copies this item. Then press \("⌘V") to paste it.")
                }
            }
            .font(.callout)
            .foregroundStyle(recorder.problem == nil ? .secondary : .primary)
            .fixedSize(horizontal: false, vertical: true)
            HStack {
                if current != nil {
                    Button("Remove shortcut") {
                        shortcuts.set(nil, for: item)
                        onClose()
                    }
                    .accessibilityIdentifier("shortcut.remove")
                }
                Spacer()
                Button("Cancel", action: onClose)
                Button("Save", action: save)
                    .buttonStyle(.borderedProminent)
                    .tint(Brand.iris)
                    .disabled(recorder.keys == nil || recorder.problem != nil)
                    .accessibilityIdentifier("shortcut.save")
            }
        }
        .padding(16)
        .onAppear { recorder.start(confirm: save) }
        .onDisappear { recorder.stop() }
    }

    private func save() {
        guard let keys = recorder.keys, recorder.problem == nil else { return }
        shortcuts.set(keys, for: item)
        onClose()
    }
}

/// The entries for the shortcut in the menu of a pinned item.
struct ItemShortcutMenu: View {
    let shortcuts: Shortcuts
    let item: ClipItem
    let edit: (ClipItem) -> Void

    var body: some View {
        if item.pinned {
            if shortcuts.keys(of: item) == nil {
                Button("Set shortcut…", systemImage: "command") { edit(item) }
            } else {
                Button("Change shortcut…", systemImage: "command") { edit(item) }
                Button("Remove shortcut", systemImage: "command.circle") { shortcuts.set(nil, for: item) }
            }
        }
    }
}

private extension KeyCombination {
    /// One key cap per key: "⌃", "⌥", "1".
    var caps: [AnyView] {
        let name = ShortcutFormat.keyName(code)
        let symbols: [Character: String] = ["⌃": "control", "⌥": "option", "⇧": "shift", "⌘": "command"]
        return text.dropLast(name.count).compactMap { symbols[$0].map { AnyView(Image(systemName: $0)) } } + [AnyView(Text(verbatim: name))]
    }
}
