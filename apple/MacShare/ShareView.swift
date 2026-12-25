import SwiftUI

/// The colors of the app (apple/Shared/ClipPresentation.swift).
private enum Brand {
    static let iris = Color("Iris")
    static let irisFill = Color(red: 0x4C / 255, green: 0x5B / 255, blue: 0xF5 / 255)
    static let online = Color(red: 0x2F / 255, green: 0xBF / 255, blue: 0x71 / 255)
    static let warning = Color(red: 0xF5 / 255, green: 0xA5 / 255, blue: 0x24 / 255)
}

struct ShareView: View {
    let sharing: Sharing
    @FocusState private var listHasKeys: Bool
    /// The row the arrow keys went to; 0 is "All my devices".
    @State private var cursor: Int?
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    var body: some View {
        let ending = sharing.ending
        VStack(alignment: .leading, spacing: 14) {
            header
            if let preview = sharing.preview {
                PreviewCard(preview: preview)
            } else if sharing.step == .preparing {
                // Room for one, so that the window opens with the right size.
                RoundedRectangle(cornerRadius: 10, style: .continuous).fill(Color.primary.opacity(0.045)).frame(height: 64)
            }
            destination
            buttons
        }
        // The window keeps its size for the moment it says so.
        .opacity(ending == nil ? 1 : 0)
        .accessibilityHidden(ending != nil)
        .overlay { if let ending { sent(ending) } }
        .padding(18)
        .frame(width: 372)
        .fixedSize(horizontal: false, vertical: true)
        .animation(reduceMotion ? nil : .easeOut(duration: 0.18), value: ending)
        .onChange(of: ending) { _, ending in
            if let ending { AccessibilityNotification.Announcement(ending).post() }
        }
        .onChange(of: sharing.problem) { _, problem in
            if let problem { AccessibilityNotification.Announcement(problem).post() }
        }
    }

    private var header: some View {
        HStack(spacing: 9) {
            Image(decorative: "BrandMark")
                .resizable()
                .frame(width: 22, height: 22)
                .clipShape(RoundedRectangle(cornerRadius: 6, style: .continuous))
            Text(verbatim: "Nearclip")
                .font(.system(size: 15, weight: .semibold))
        }
    }

    private func sent(_ text: String) -> some View {
        VStack(spacing: 10) {
            Image(systemName: "checkmark.circle.fill")
                .font(.system(size: 46))
                .foregroundStyle(Brand.online)
            Text(verbatim: text)
                .font(.system(size: 15, weight: .semibold))
                .multilineTextAlignment(.center)
        }
        .transition(.opacity.combined(with: .scale(scale: 0.9)))
        .accessibilityElement(children: .combine)
        .accessibilityIdentifier("share.sent")
    }

    // MARK: Where it goes

    @ViewBuilder
    private var destination: some View {
        switch sharing.step {
        case .preparing:
            HStack(spacing: 8) {
                ProgressView().controlSize(.small)
                Text("Preparing…").foregroundStyle(.secondary)
            }
            .font(.system(size: 12.5))
            // As high as a note, which often takes its place, so that the window can stay as it is.
            .frame(maxWidth: .infinity, minHeight: 35)
        case .unsupported(let why):
            Note(symbol: "exclamationmark.triangle.fill", tint: Brand.warning, text: Text(verbatim: why))
        case .unreachable:
            Note(symbol: "exclamationmark.triangle.fill", tint: Brand.warning, text: Text("Nearclip couldn't start"), action: Text("Try again")) { sharing.tryAgain() }
        case .choosing, .sending, .sent:
            if let paused = sharing.state?.paused {
                Note(symbol: "pause.circle.fill", tint: Brand.warning, text: Text(verbatim: paused), action: Text("Resume Syncing")) { sharing.resume() }
            } else if let problem = sharing.problem {
                Note(symbol: "exclamationmark.triangle.fill", tint: Brand.warning, text: Text(verbatim: problem))
            }
            if sharing.devices.isEmpty {
                Note(symbol: "laptopcomputer.and.iphone", tint: Brand.iris, text: Text("No other devices yet"), action: Text("Add Device…")) { sharing.addDevice() }
            } else {
                VStack(alignment: .leading, spacing: 7) {
                    Text("Send to")
                        .font(.system(size: 12, weight: .semibold))
                        .foregroundStyle(.secondary)
                        .accessibilityAddTraits(.isHeader)
                    Group {
                        if sharing.devices.count > 5 {
                            // The first ones of many, so that the buttons stay on the screen.
                            ScrollViewReader { scroll in
                                ScrollView { list }
                                    .frame(height: 262)
                                    .onChange(of: cursor) { scroll.scrollTo(cursor) }
                            }
                        } else {
                            list
                        }
                    }
                    .background(Color.primary.opacity(0.045))
                    .clipShape(RoundedRectangle(cornerRadius: 10, style: .continuous))
                }
                .disabled(sharing.step != .choosing)
            }
        }
    }

    private var list: some View {
        VStack(spacing: 0) {
            row(0, isOn: sharing.picked == nil, isAble: sharing.devices.contains(where: \.isAble)) {
                DeviceLabel(symbol: "laptopcomputer.and.iphone", name: Text("All my devices"), isOnline: sharing.devices.contains(where: \.isOnline))
            } set: { sharing.pickAll($0) }
            .accessibilityIdentifier("share.all")
            ForEach(Array(sharing.devices.enumerated()), id: \.element.id) { number, device in
                Divider().padding(.leading, 50)
                row(number + 1, isOn: sharing.picked?.contains(device.id) == true, isAble: device.isAble) {
                    DeviceLabel(symbol: device.symbol, name: Text(verbatim: device.name), status: device.status, isOnline: device.isOnline, isAble: device.isAble)
                } set: { sharing.pick(device, $0) }
                .accessibilityIdentifier("share.device")
            }
        }
        // The arrow keys and Space work without "Keyboard navigation", which only few have turned on.
        .focusable(interactions: .edit)
        .focusEffectDisabled()
        .focused($listHasKeys)
        .onKeyPress(.downArrow) { move(1) }
        .onKeyPress(.upArrow) { move(-1) }
        .onKeyPress(.space) { toggle() }
        .onAppear { listHasKeys = true }
        // It loses them while something is on its way.
        .onChange(of: sharing.step) { _, step in
            if step == .choosing { listHasKeys = true }
        }
    }

    private func row(_ number: Int, isOn: Bool, isAble: Bool, @ViewBuilder label: () -> some View, set: @escaping (Bool) -> Void) -> some View {
        Toggle(isOn: Binding(get: { isOn && isAble }, set: set), label: label)
            .toggleStyle(PickStyle())
            .background(cursor == number && listHasKeys ? Color.primary.opacity(0.07) : Color.clear)
            .disabled(!isAble)
            .id(number)
    }

    private func move(_ step: Int) -> KeyPress.Result {
        cursor = min(max((cursor ?? (step > 0 ? -1 : sharing.devices.count + 1)) + step, 0), sharing.devices.count)
        return .handled
    }

    private func toggle() -> KeyPress.Result {
        guard let cursor else { return .ignored }
        if cursor == 0 {
            sharing.pickAll(sharing.picked != nil)
        } else if sharing.devices.indices.contains(cursor - 1) {
            let device = sharing.devices[cursor - 1]
            sharing.pick(device, sharing.picked?.contains(device.id) != true)
        }
        return .handled
    }

    // MARK: Buttons

    private var buttons: some View {
        HStack(spacing: 8) {
            if case .sending(let part) = sharing.step {
                if let part {
                    ProgressView(value: part).tint(Brand.iris).accessibilityLabel(Text("Sending…"))
                } else {
                    ProgressView().controlSize(.small)
                    Text("Sending…").font(.system(size: 12.5)).foregroundStyle(.secondary)
                }
            }
            Spacer(minLength: 12)
            Button("Cancel") { sharing.cancel() }
                .keyboardShortcut(.cancelAction)
                .accessibilityIdentifier("share.cancel")
            Button("Send") { sharing.send() }
                .keyboardShortcut(.defaultAction)
                .buttonStyle(.borderedProminent)
                .tint(Brand.irisFill)
                .disabled(!sharing.canSend)
                .accessibilityIdentifier("share.send")
        }
        .controlSize(.large)
    }
}

/// A row that is checked at its end.
private struct PickStyle: ToggleStyle {
    func makeBody(configuration: Configuration) -> some View {
        Button { configuration.isOn.toggle() } label: {
            HStack(spacing: 8) {
                configuration.label
                Spacer(minLength: 8)
                Image(systemName: configuration.isOn ? "checkmark.circle.fill" : "circle")
                    .font(.system(size: 17))
                    .foregroundStyle(configuration.isOn ? AnyShapeStyle(Brand.iris) : AnyShapeStyle(.tertiary))
            }
            .padding(.horizontal, 10)
            .padding(.vertical, 7)
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .accessibilityRepresentation { Toggle(isOn: configuration.$isOn) { configuration.label }.toggleStyle(.checkbox) }
    }
}

/// A device as the settings show it.
private struct DeviceLabel: View {
    let symbol: String
    let name: Text
    var status: String?
    let isOnline: Bool
    var isAble = true

    var body: some View {
        HStack(spacing: 10) {
            Image(systemName: symbol)
                .font(.system(size: 14))
                .foregroundStyle(isOnline ? Brand.iris : Color.secondary)
                .frame(width: 30, height: 30)
                .background(RoundedRectangle(cornerRadius: 7, style: .continuous).fill(Brand.iris.opacity(isOnline ? 0.12 : 0.05)))
                .accessibilityHidden(true)
            VStack(alignment: .leading, spacing: 1) {
                name.font(.system(size: 13, weight: .medium)).lineLimit(1)
                if let status {
                    HStack(alignment: .firstTextBaseline, spacing: 5) {
                        Circle()
                            .fill(!isAble ? Brand.warning : isOnline ? Brand.online : Color.secondary.opacity(0.5))
                            .frame(width: 6, height: 6)
                            .accessibilityHidden(true)
                        Text(verbatim: status).font(.system(size: 11.5)).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
                    }
                }
            }
        }
    }
}

/// What is shared.
private struct PreviewCard: View {
    let preview: SharedItem.Preview

    var body: some View {
        let isAlone = preview.rows.count == 1
        VStack(alignment: .leading, spacing: 8) {
            ForEach(preview.rows) { row in
                HStack(spacing: 10) {
                    tile(row, size: isAlone ? 44 : 28)
                    VStack(alignment: .leading, spacing: 2) {
                        (Text(verbatim: row.title).fontWeight(row.rest.isEmpty ? .regular : .semibold) + Text(verbatim: row.rest).foregroundColor(.secondary))
                            .font(.system(size: 13))
                            .lineLimit(row.detail == nil ? 4 : 1)
                            .truncationMode(row.detail == nil ? .tail : .middle)
                        if let detail = row.detail { Text(verbatim: detail).font(.system(size: 11.5)).foregroundStyle(.secondary) }
                    }
                    Spacer(minLength: 0)
                }
                .accessibilityElement(children: .combine)
            }
            if preview.more > 0 {
                Text(verbatim: "+\(preview.more.formatted())").font(.system(size: 11.5)).foregroundStyle(.secondary).padding(.leading, 38)
            }
        }
        .padding(10)
        .frame(maxWidth: .infinity, alignment: .leading)
        .background(RoundedRectangle(cornerRadius: 10, style: .continuous).fill(Color.primary.opacity(0.045)))
        .accessibilityIdentifier("share.preview")
    }

    @ViewBuilder
    private func tile(_ row: SharedItem.Preview.Row, size: CGFloat) -> some View {
        let shape = RoundedRectangle(cornerRadius: size / 5, style: .continuous), isLink = row.symbol == "link"
        if let picture = row.picture {
            Image(nsImage: picture).resizable().scaledToFill().frame(width: size, height: size).clipShape(shape)
        } else {
            Image(systemName: row.symbol)
                .font(.system(size: size * 0.38, weight: .medium))
                .foregroundStyle(isLink ? Brand.iris : Color.secondary)
                .frame(width: size, height: size)
                .background(shape.fill(isLink ? Brand.iris.opacity(0.12) : Color.primary.opacity(0.06)))
        }
    }
}

/// Something the user has to know, with what can be done about it.
private struct Note: View {
    let symbol: String
    let tint: Color
    let text: Text
    var action: Text?
    var run: () -> Void = {}

    var body: some View {
        HStack(spacing: 9) {
            Image(systemName: symbol).foregroundStyle(tint)
            text.fixedSize(horizontal: false, vertical: true)
            Spacer(minLength: 6)
            if let action {
                Button(action: run) { action.fontWeight(.semibold) }
                    .buttonStyle(.borderless)
                    .foregroundStyle(Brand.iris)
                    .fixedSize()
                    .accessibilityIdentifier("share.fix")
            }
        }
        .font(.system(size: 12.5))
        .padding(.horizontal, 12)
        .padding(.vertical, 10)
        .background(RoundedRectangle(cornerRadius: 10, style: .continuous).fill(tint.opacity(0.12)))
        .accessibilityElement(children: .contain)
    }
}
