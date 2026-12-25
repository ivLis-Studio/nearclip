import NearclipKit
import SwiftUI

/// The filters of the history by kind, device and date (DESIGN.md §9.4, §11.5).
struct HistoryScope: Hashable {
    enum Period: Hashable {
        case today, yesterday, week
        /// Any moment of the day.
        case day(Date)
    }

    /// What a text has to be or contain; nil for anything.
    var kind: TextKind?
    /// Id of the device something was copied on; nil for all.
    var device: String?
    /// nil: any time.
    var period: Period?

    var isActive: Bool { kind != nil || narrowsClips }
    /// Not every copy of an item counts, so an item can have another time and device with it.
    var narrowsClips: Bool { device != nil || period != nil }

    func contains(_ sc: StoredClip) -> Bool {
        guard device == nil || sc.clip.src == device else { return false }
        guard let period else { return true }
        let calendar = Calendar.current, copied = Date(timeIntervalSince1970: Double(sc.orderingTs) / 1000)
        switch period {
        case .today: return calendar.isDateInToday(copied)
        case .yesterday: return calendar.isDateInYesterday(copied)
        case .week:
            // Today and the six days before it.
            guard let start = calendar.date(byAdding: .day, value: -6, to: calendar.startOfDay(for: Date())) else { return true }
            return copied >= start
        case .day(let day): return calendar.isDate(copied, inSameDayAs: day)
        }
    }
}

extension HistoryScope.Period {
    var title: String {
        switch self {
        case .today: return String(localized: "Today")
        case .yesterday: return String(localized: "Yesterday")
        case .week: return String(localized: "Last 7 days")
        case .day(let day): return day.formatted(date: .abbreviated, time: .omitted)
        }
    }
}

extension TextKind {
    /// What a text can be besides a text, in the order in which the menus have it.
    static let special: [TextKind] = [.phone, .email, .address, .account, .date, .color]

    var title: String {
        switch self {
        case .text: return String(localized: "Text")
        case .link: return String(localized: "Links")
        case .image: return String(localized: "Images")
        case .phone: return String(localized: "Phone numbers")
        case .email: return String(localized: "Email addresses")
        case .address: return String(localized: "Addresses")
        case .account: return String(localized: "Account numbers")
        case .date: return String(localized: "Dates")
        case .color: return String(localized: "Colors")
        }
    }

    var symbol: String {
        switch self {
        case .text: return "text.alignleft"
        case .link: return "link"
        case .image: return "photo"
        case .phone: return "phone"
        case .email: return "envelope"
        case .address: return "mappin.and.ellipse"
        case .account: return "building.columns"
        case .date: return "calendar"
        case .color: return "paintpalette"
        }
    }
}

/// A device that has something in the history, also one that is not in the group any more.
struct HistoryDevice: Identifiable, Hashable {
    let id: String
    let name: String
    let symbol: String
}

extension AppModel {
    /// This device first, then the others by name.
    var historyDevices: [HistoryDevice] {
        var newest: [String: StoredClip] = [:]
        for sc in history where newest[sc.clip.src] == nil { newest[sc.clip.src] = sc }
        return newest.values.map { HistoryDevice(id: $0.clip.src, name: sourceName($0), symbol: sourceSymbol($0)) }.sorted { a, b in
            if (a.id == deviceId) != (b.id == deviceId) { return a.id == deviceId }
            return a.name.localizedStandardCompare(b.name) == .orderedAscending
        }
    }

    /// The device that is filtered by.
    var scopeDevice: HistoryDevice? {
        guard let id = scope.device else { return nil }
        return historyDevices.first { $0.id == id }
            ?? HistoryDevice(id: id, name: id == deviceId ? thisDeviceLabel : deviceName(id), symbol: deviceSymbol(id))
    }

    /// From the oldest item to today: the days there are to choose from.
    var historyDays: ClosedRange<Date> {
        let now = Date()
        return min(history.last.map { Date(timeIntervalSince1970: Double($0.orderingTs) / 1000) } ?? now, now)...now
    }
}

/// The button with the filters by kind, device and date, for the end of the search field. It is filled while one is on.
struct HistoryScopeButton: View {
    @Bindable var model: AppModel
    @State private var choosingDay = false
    @State private var day = Date()

    var body: some View {
        Menu {
            Choices(model: model) {
                if case .day(let chosen)? = model.scope.period { day = chosen } else { day = Date() }
                choosingDay = true
            }
        } label: {
            Image(systemName: model.scope.isActive ? "line.3.horizontal.decrease.circle.fill" : "line.3.horizontal.decrease.circle")
                #if os(iOS)
                .font(.title2)
                .foregroundStyle(Brand.iris)
                .frame(minWidth: 40, minHeight: 40)
                .contentShape(Rectangle())
                #else
                .foregroundStyle(model.scope.isActive ? AnyShapeStyle(Brand.iris) : AnyShapeStyle(.secondary))
                #endif
        }
        .pickerStyle(.inline)
        .accessibilityLabel(Text("Filter by kind, device and date"))
        .accessibilityValue(Text(verbatim: [model.scope.kind?.title, model.scopeDevice?.name, model.scope.period?.title].compactMap { $0 }.joined(separator: ", ")))
        .accessibilityIdentifier("history.scope")
        .popover(isPresented: $choosingDay, arrowEdge: .bottom) {
            #if os(iOS)
            // A sheet on a phone, as tall as a month with six weeks. It scrolls in landscape and with larger text.
            ScrollView { calendar }
                .scrollBounceBehavior(.basedOnSize)
                .frame(minWidth: 280, idealWidth: 340, idealHeight: 450)
                .presentationDetents([.height(480), .large])
            #else
            calendar
            #endif
        }
    }

    /// A view of its own, so that the history is only looked through for its devices when the menu opens.
    private struct Choices: View {
        @Bindable var model: AppModel
        let chooseDay: () -> Void

        var body: some View {
            Picker("Kind", selection: $model.scope.kind) {
                Text("All kinds").tag(nil as TextKind?)
                ForEach(TextKind.special, id: \.self) { kind in Label { Text(verbatim: kind.title) } icon: { Image(systemName: kind.symbol) }.tag(Optional(kind)) }
            }
            Picker("Device", selection: $model.scope.device) {
                Text("All devices").tag(nil as String?)
                ForEach(model.historyDevices) { device in
                    Label { Text(verbatim: device.name) } icon: { Image(systemName: device.symbol) }.tag(Optional(device.id))
                }
            }
            Picker("Date", selection: $model.scope.period) {
                Text("Any time").tag(nil as HistoryScope.Period?)
                ForEach([HistoryScope.Period.today, .yesterday, .week], id: \.self) { Text(verbatim: $0.title).tag(Optional($0)) }
                if case .day? = model.scope.period { Text(verbatim: model.scope.period?.title ?? "").tag(model.scope.period) }
            }
            Button("Choose a day…", systemImage: "calendar", action: chooseDay)
            if model.scope.isActive {
                Divider()
                Button("Clear filters", systemImage: "xmark") { model.scope = HistoryScope() }
            }
        }
    }

    private var calendar: some View {
        VStack(alignment: .trailing, spacing: 8) {
            DatePicker("Date", selection: $day, in: model.historyDays, displayedComponents: .date)
                .datePickerStyle(.graphical)
                .labelsHidden()
            Button("Done") {
                model.scope.period = .day(day)
                choosingDay = false
            }
            .buttonStyle(.borderedProminent)
            .keyboardShortcut(.defaultAction)
            .accessibilityIdentifier("history.scope.done")
        }
        .tint(Brand.iris)
        .padding()
    }
}

/// The active filters, each with a button that takes it away.
struct HistoryScopeChips: View {
    let model: AppModel

    var body: some View {
        if let kind = model.scope.kind {
            chip(kind.title, kind.symbol) { model.scope.kind = nil }.accessibilityIdentifier("history.scope.kind")
        }
        if let device = model.scopeDevice {
            chip(device.name, device.symbol) { model.scope.device = nil }.accessibilityIdentifier("history.scope.device")
        }
        if let period = model.scope.period {
            chip(period.title, "calendar") { model.scope.period = nil }.accessibilityIdentifier("history.scope.date")
        }
    }

    #if os(iOS)
    private static let padding = EdgeInsets(top: 7, leading: 12, bottom: 7, trailing: 12)
    #else
    private static let padding = EdgeInsets(top: 4, leading: 10, bottom: 4, trailing: 10)
    #endif

    private func chip(_ title: String, _ symbol: String, remove: @escaping () -> Void) -> some View {
        Button(action: remove) {
            HStack(spacing: 5) {
                Image(systemName: symbol)
                Text(verbatim: title).lineLimit(1)
                Image(systemName: "xmark").font(.caption2.weight(.bold))
            }
            .padding(Self.padding)
            .background(Capsule().fill(Brand.iris.opacity(0.14)))
            .contentShape(Capsule())
        }
        .buttonStyle(.plain)
        .foregroundStyle(Brand.iris)
        .accessibilityLabel(Text("Remove filter: \(title)"))
    }
}
