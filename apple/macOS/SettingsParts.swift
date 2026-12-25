import AppKit
import SwiftUI

// What the pages of the settings are made of (DESIGN.md §10.6).

/// A place that a result of the search leads to: it comes into view and shines for a moment.
private struct Anchored: ViewModifier {
    @Environment(SettingsNavigation.self) private var nav
    let id: String
    /// How far the light goes beyond it.
    let margin: CGFloat
    let radius: CGFloat

    func body(content: Content) -> some View {
        let isOn = nav.highlight == id
        content
            .background(RoundedRectangle(cornerRadius: radius, style: .continuous).fill(Brand.iris.opacity(isOn ? 0.16 : 0)).padding(-margin))
            .background(Revealer(isOn: isOn))
    }

    /// Scrolls by itself. ScrollViewReader leaves that out now and then when the page has only just been made.
    private struct Revealer: NSViewRepresentable {
        let isOn: Bool

        final class Mark: NSView {
            var isOn = false

            func reveal() {
                guard isOn, window != nil, let scroll = enclosingScrollView, let page = scroll.documentView else { return }
                let clip = scroll.contentView, place = convert(bounds, to: page)
                let y = min(max(place.midY - clip.bounds.height / 2, 0), max(page.frame.height - clip.bounds.height, 0))
                guard abs(y - clip.bounds.minY) > 1 else { return }
                NSAnimationContext.runAnimationGroup { context in
                    context.duration = NSWorkspace.shared.accessibilityDisplayShouldReduceMotion ? 0 : 0.25
                    context.timingFunction = CAMediaTimingFunction(name: .easeOut)
                    clip.animator().setBoundsOrigin(NSPoint(x: clip.bounds.minX, y: y))
                }
                scroll.reflectScrolledClipView(clip)
            }
        }

        func makeNSView(context: Context) -> Mark { Mark() }

        func updateNSView(_ mark: Mark, context: Context) {
            guard mark.isOn != isOn else { return }
            mark.isOn = isOn
            guard isOn else { return }
            // A page that has only just been made knows a moment later how high it is.
            for wait in [0.02, 0.35] { DispatchQueue.main.asyncAfter(deadline: .now() + wait) { mark.reveal() } }
        }
    }
}

extension View {
    func anchored(_ item: SettingsItem, margin: CGFloat = 0, radius: CGFloat = 0) -> some View { modifier(Anchored(id: item.id, margin: margin, radius: radius)) }

    /// The surface of rows, tiles and pictures.
    func settingsCard(_ radius: CGFloat = 15) -> some View {
        let shape = RoundedRectangle(cornerRadius: radius, style: .continuous)
        return background(ClipCard.surface).clipShape(shape).overlay(shape.strokeBorder(Color.primary.opacity(0.07)))
    }
}

/// The line below a row. The last one of a block is cut off.
struct RowLine: View {
    /// The stack makes it lie flat: a divider in the label of a button would stand upright.
    var body: some View { VStack(spacing: 0) { Divider() }.padding(.leading, 16).opacity(0.55) }
}

/// Rows on one card.
struct Block<Content: View>: View {
    var title: LocalizedStringKey?
    var footer: LocalizedStringKey?
    @ViewBuilder let content: Content

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            if let title { BlockTitle(title: title) }
            VStack(spacing: 0) { content }
                .padding(.bottom, -1)
                .settingsCard()
            if let footer { Text(footer).font(.system(size: 11.5)).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true).padding(.leading, 4) }
        }
    }
}

struct BlockTitle: View {
    let title: LocalizedStringKey
    var body: some View { Text(title).font(.system(size: 13, weight: .semibold)).padding(.leading, 4).accessibilityAddTraits(.isHeader) }
}

struct SettingRow<Control: View>: View {
    let item: SettingsItem
    /// In place of the one that is always the same.
    var detail: String?
    @ViewBuilder let control: Control

    init(_ item: SettingsItem, detail: String? = nil, @ViewBuilder control: () -> Control) { (self.item, self.detail, self.control) = (item, detail, control()) }

    var body: some View {
        PlainRow(title: item.title, detail: detail ?? item.detail) { control }.anchored(item)
    }
}

/// A row that the search does not know.
struct PlainRow<Control: View>: View {
    let title: String
    var detail: String?
    @ViewBuilder let control: Control

    var body: some View {
        HStack(spacing: 16) {
            VStack(alignment: .leading, spacing: 2) {
                Text(verbatim: title).font(.system(size: 13))
                if let detail { Text(verbatim: detail).font(.system(size: 11.5)).foregroundStyle(.secondary) }
            }
            .fixedSize(horizontal: false, vertical: true)
            Spacer(minLength: 8)
            control
        }
        .padding(.horizontal, 16)
        .padding(.vertical, 10)
        .frame(minHeight: 46)
        .overlay(alignment: .bottom) { RowLine() }
    }
}

struct SwitchRow: View {
    let item: SettingsItem
    var detail: String?
    var isEnabled = true
    @Binding var isOn: Bool

    init(_ item: SettingsItem, detail: String? = nil, isEnabled: Bool = true, isOn: Binding<Bool>) { (self.item, self.detail, self.isEnabled, _isOn) = (item, detail, isEnabled, isOn) }

    var body: some View {
        SettingRow(item, detail: detail) {
            Toggle(isOn: $isOn) { Text(verbatim: item.title) }
                .labelsHidden()
                .toggleStyle(.switch)
                .controlSize(.small)
                .tint(Brand.irisFill)
                .accessibilityIdentifier("settings." + item.id)
        }
        .disabled(!isEnabled)
        .opacity(isEnabled ? 1 : 0.5)
    }
}

/// One of two pictures to choose from.
struct PictureChoice<Picture: View>: View {
    let title: LocalizedStringKey, detail: LocalizedStringKey
    let isOn: Bool
    let action: () -> Void
    @ViewBuilder let picture: Picture
    @State private var isHovered = false

    var body: some View {
        let shape = RoundedRectangle(cornerRadius: 17, style: .continuous)
        Button(action: action) {
            VStack(spacing: 0) {
                picture
                    .frame(maxWidth: .infinity)
                    .frame(height: 138)
                    .clipped()
                HStack(spacing: 10) {
                    Image(systemName: isOn ? "checkmark.circle.fill" : "circle")
                        .font(.system(size: 17))
                        .foregroundStyle(isOn ? AnyShapeStyle(Brand.iris) : AnyShapeStyle(.tertiary))
                        .contentTransition(.symbolEffect(.replace))
                    VStack(alignment: .leading, spacing: 1) {
                        Text(title).font(.system(size: 13.5, weight: .semibold))
                        Text(detail).font(.system(size: 11.5)).foregroundStyle(.secondary)
                    }
                    .multilineTextAlignment(.leading)
                    Spacer(minLength: 0)
                }
                .padding(.horizontal, 14)
                .padding(.vertical, 11)
                .frame(maxHeight: .infinity, alignment: .top)
            }
            .background(ClipCard.surface)
            .clipShape(shape)
            .overlay(shape.strokeBorder(isOn ? Brand.iris : Color.primary.opacity(isHovered ? 0.2 : 0.08), lineWidth: isOn ? 2.5 : 1))
            .contentShape(shape)
        }
        .buttonStyle(.plain)
        .onHover { isHovered = $0 }
        .animation(.easeOut(duration: 0.15), value: isOn)
        .accessibilityElement(children: .ignore)
        .accessibilityLabel(Text(title))
        .accessibilityHint(Text(detail))
        .accessibilityAddTraits(isOn ? [.isButton, .isSelected] : .isButton)
        .accessibilityAction(.default, action)
    }
}

/// ⌃ ⌥ V
struct KeyCaps: View {
    let keys: [String]

    var body: some View {
        HStack(spacing: 4) {
            ForEach(Array(keys.enumerated()), id: \.offset) { _, key in
                Text(verbatim: key)
                    .font(.system(size: 12, weight: .medium, design: .rounded))
                    .padding(.horizontal, 7)
                    .frame(minWidth: 24, minHeight: 23)
                    .background(RoundedRectangle(cornerRadius: 6, style: .continuous).fill(Color.primary.opacity(0.06)))
                    .overlay(RoundedRectangle(cornerRadius: 6, style: .continuous).strokeBorder(Color.primary.opacity(0.1)))
            }
        }
    }
}

// MARK: - The pictures on the page about the history window

/// A small desktop with the history on it.
struct DesktopPicture: View {
    let look: MacSettings.Look

    var body: some View {
        ZStack(alignment: look == .bar ? .bottom : .center) {
            Brand.iris.opacity(0.13)
            RoundedRectangle(cornerRadius: 7, style: .continuous)
                .fill(ClipCard.surface.opacity(0.7))
                .overlay(alignment: .topLeading) { VStack(alignment: .leading, spacing: 6) { ForEach([92, 120, 74], id: \.self) { line($0, 0.09) } }.padding(12) }
                .padding(.horizontal, 44)
                .padding(.top, 18)
                .padding(.bottom, look == .bar ? 30 : 18)
            if look == .bar { bar } else { popup }
        }
    }

    /// The cards go on beyond the edge, without making the place wider.
    private var bar: some View {
        Color.clear
            .frame(height: 60)
            .overlay(alignment: .leading) {
                HStack(spacing: 7) {
                    ForEach(0..<9, id: \.self) { i in
                        RoundedRectangle(cornerRadius: 6, style: .continuous)
                            .fill(ClipCard.surface)
                            .overlay(alignment: .topLeading) { VStack(alignment: .leading, spacing: 4) { line(16, 0.25); line(i % 2 == 0 ? 28 : 22, 0.1) }.padding(6) }
                            .overlay(RoundedRectangle(cornerRadius: 6, style: .continuous).strokeBorder(i == 0 ? Brand.iris : Color.primary.opacity(0.08), lineWidth: i == 0 ? 2 : 1))
                            .frame(width: 44, height: 42)
                    }
                }
                .fixedSize()
                .padding(.leading, 11)
            }
            .background(UnevenRoundedRectangle(topLeadingRadius: 10, topTrailingRadius: 10, style: .continuous).fill(ClipCard.surface.opacity(0.75)).shadow(color: .black.opacity(0.14), radius: 6))
    }

    private var popup: some View {
        VStack(alignment: .leading, spacing: 5) {
            ForEach(0..<4, id: \.self) { i in
                HStack(spacing: 6) {
                    RoundedRectangle(cornerRadius: 3).fill(Brand.iris.opacity(0.3)).frame(width: 12, height: 12)
                    line([44, 32, 48, 26][i], 0.2)
                    Spacer(minLength: 0)
                }
                .padding(4)
                .background(RoundedRectangle(cornerRadius: 5, style: .continuous).fill(i == 0 ? Brand.iris.opacity(0.18) : .clear))
            }
        }
        .padding(6)
        .frame(width: 92)
        .background(RoundedRectangle(cornerRadius: 10, style: .continuous).fill(ClipCard.surface).shadow(color: .black.opacity(0.2), radius: 8, y: 2))
    }

    private func line(_ width: CGFloat, _ strength: Double) -> some View { Capsule().fill(Color.primary.opacity(strength)).frame(width: width, height: 4) }
}

/// What happens to an item: onto the clipboard, or into the text of another app.
struct ChoicePicture: View {
    let pastes: Bool

    var body: some View {
        HStack(spacing: 14) {
            RoundedRectangle(cornerRadius: 8, style: .continuous)
                .fill(ClipCard.surface)
                .overlay(alignment: .topLeading) { VStack(alignment: .leading, spacing: 5) { line(20, 0.25); line(38, 0.12); line(28, 0.12) }.padding(9) }
                .overlay(RoundedRectangle(cornerRadius: 8, style: .continuous).strokeBorder(Brand.iris, lineWidth: 2))
                .frame(width: 58, height: 62)
            Image(systemName: "arrow.right").font(.system(size: 14, weight: .semibold)).foregroundStyle(Brand.iris)
            if pastes {
                RoundedRectangle(cornerRadius: 8, style: .continuous)
                    .fill(ClipCard.surface)
                    .overlay(alignment: .topLeading) {
                        VStack(alignment: .leading, spacing: 8) {
                            line(74, 0.12)
                            HStack(spacing: 4) {
                                Capsule().fill(Brand.iris.opacity(0.45)).frame(width: 46, height: 9)
                                Rectangle().fill(Brand.iris).frame(width: 2, height: 15)
                            }
                            line(52, 0.12)
                        }
                        .padding(11)
                    }
                    .overlay(RoundedRectangle(cornerRadius: 8, style: .continuous).strokeBorder(Color.primary.opacity(0.1)))
                    .frame(width: 104, height: 72)
            } else {
                Image(systemName: "clipboard")
                    .font(.system(size: 50, weight: .light))
                    .foregroundStyle(.secondary)
                    .overlay(alignment: .bottomTrailing) {
                        Image(systemName: "checkmark.circle.fill").font(.system(size: 19)).foregroundStyle(.white, Brand.irisFill).offset(x: 6, y: 3)
                    }
            }
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .background(Brand.iris.opacity(0.07))
    }

    private func line(_ width: CGFloat, _ strength: Double) -> some View { Capsule().fill(Color.primary.opacity(strength)).frame(width: width, height: 5) }
}
