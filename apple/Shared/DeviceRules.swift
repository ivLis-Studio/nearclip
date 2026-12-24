import NearclipKit
import SwiftUI

/// "What Pixel 9 gets": the kinds and the times of one device, which every device keeps to (PROTOCOL.md §14.5, DESIGN.md
/// §9.12). Sections for a form.
struct DeviceRuleEditor: View {
    let model: AppModel
    let device: MemberRecord

    /// Monday to Friday from nine to six, until the user says something else.
    private static let first = RuleTimes(days: [1, 2, 3, 4, 5], from: 540, to: 1080)

    var body: some View {
        let rule = model.rule(for: device.id)
        Section {
            ForEach(RuleText.kinds(for: device), id: \.self) { kind in
                Toggle(isOn: Binding(get: { RuleText.has(kind, rule, device) }, set: { set(kind, $0) })) { Text(RuleText.title(kind)) }
                    .accessibilityIdentifier("rule." + kind.rawValue)
            }
        } header: {
            if device.id == model.deviceId { Text("What this device gets") } else { Text("What \(device.name) gets") }
        } footer: {
            VStack(alignment: .leading, spacing: 4) {
                Text("All your devices keep to this. What you send by hand always goes there.")
                if !rule.isEmpty, let names = model.devicesWithoutRules { Text("Update \(names) so that this works there too.") }
            }
        }
        Section {
            Toggle("Only at certain times", isOn: Binding(get: { rule.when != nil }, set: { on in change { $0.when = on ? Self.first : nil } }))
                .accessibilityIdentifier("rule.times")
            if let when = rule.when {
                VStack(alignment: .leading, spacing: 8) {
                    Text("Days")
                    WeekdayButtons(chosen: when.days) { days in change { $0.when?.days = days } }
                }
                .accessibilityElement(children: .contain)
                DatePicker("From", selection: time(when.from) { minute in change { $0.when?.from = minute } }, displayedComponents: .hourAndMinute)
                    .accessibilityIdentifier("rule.from")
                DatePicker("To", selection: time(when.to) { minute in change { $0.when?.to = minute } }, displayedComponents: .hourAndMinute)
                    .accessibilityIdentifier("rule.to")
            }
        } footer: {
            if rule.when != nil { Text("What you copy at other times never goes there, not even later.") }
        }
    }

    private func change(_ change: (inout DeviceRule) -> Void) {
        var rule = model.rule(for: device.id)
        change(&rule)
        model.setRule(rule, for: device.id)
    }

    private func set(_ kind: RuleKind, _ on: Bool) {
        let shown = RuleText.kinds(for: device)
        change { rule in
            let now = shown.filter { $0 == kind ? on : RuleText.has($0, rule, device) }
            // Copied files have no switch for a phone. It gets them unless it gets nothing.
            let hidden = now.isEmpty ? [] : RuleKind.allCases.filter { !shown.contains($0) }
            let kinds = RuleKind.allCases.filter { now.contains($0) || hidden.contains($0) }
            rule.kinds = kinds.count == RuleKind.allCases.count ? nil : kinds
        }
    }

    /// A minute of the day as a time on some day without a change of the clocks.
    private func time(_ minute: Int, set: @escaping (Int) -> Void) -> Binding<Date> {
        let calendar = Calendar.current
        return Binding {
            RuleText.date(minute)
        } set: { date in
            let c = calendar.dateComponents([.hour, .minute], from: date)
            set((c.hour ?? 0) * 60 + (c.minute ?? 0))
        }
    }
}

/// Seven round buttons in the order of the user's calendar. One of them stays on.
private struct WeekdayButtons: View {
    let chosen: [Int]
    var change: ([Int]) -> Void
    @ScaledMetric(relativeTo: .callout) private var size: CGFloat = 34

    var body: some View {
        WrappingRow(spacing: 8) {
            ForEach(RuleText.week, id: \.self) { day in
                let on = chosen.contains(day)
                Button {
                    let days = on ? chosen.filter { $0 != day } : chosen + [day]
                    if !days.isEmpty { change(days.sorted()) }
                } label: {
                    Text(verbatim: RuleText.letter(day))
                        .font(.callout.weight(on ? .semibold : .regular))
                        .foregroundStyle(on ? Color.white : Color.primary)
                        .frame(width: size, height: size)
                        .background(Circle().fill(on ? Brand.irisFill : Color.primary.opacity(0.07)))
                        .contentShape(Circle())
                }
                .buttonStyle(.plain)
                .accessibilityLabel(Text(verbatim: RuleText.name(day)))
                .accessibilityAddTraits(on ? .isSelected : [])
                .accessibilityIdentifier("rule.day.\(day)")
            }
        }
    }
}

/// How a rule reads: "Links · Weekdays 09:00–18:00".
enum RuleText {
    /// The kinds with a switch, in the order they are named in. Copied files only go to computers by themselves.
    static func kinds(for device: MemberRecord) -> [RuleKind] {
        RuleKind.allCases.filter { $0 != .file || !["ios", "android"].contains(device.platform) }
    }

    static func has(_ kind: RuleKind, _ rule: DeviceRule, _ device: MemberRecord) -> Bool { rule.kinds?.contains(kind) ?? true }

    static func title(_ kind: RuleKind) -> LocalizedStringResource {
        switch kind {
        case .text: return "Text"
        case .link: return "Links"
        case .image: return "Images"
        case .file: return "Copied files"
        case .code: return "Verification codes"
        }
    }

    static func summary(_ rule: DeviceRule, for device: MemberRecord) -> String? {
        var parts: [String] = []
        let shown = kinds(for: device), given = shown.filter { has($0, rule, device) }
        if given.isEmpty { return String(localized: "Nothing") }
        if given.count < shown.count { parts.append(list(given.map { String(localized: title($0)) })) }
        if let when = rule.when { parts.append(days(when.days) + hours(when)) }
        return parts.isEmpty ? nil : parts.joined(separator: " · ")
    }

    private static func days(_ days: [Int]) -> String {
        switch days {
        case [1, 2, 3, 4, 5, 6, 7]: return String(localized: "Every day")
        case [1, 2, 3, 4, 5]: return String(localized: "Weekdays")
        case [6, 7]: return String(localized: "Weekends")
        default: return list(week.filter(days.contains).map { Calendar.current.shortStandaloneWeekdaySymbols[index($0)] })
        }
    }

    /// With commas only. The system's lists have an "and" that is too much for so few words.
    private static func list(_ words: [String]) -> String {
        words.joined(separator: ["ja", "zh"].contains(Locale.current.language.languageCode?.identifier) ? "、" : ", ")
    }

    /// Nothing when it is the whole day.
    private static func hours(_ when: RuleTimes) -> String {
        guard when.from != when.to else { return "" }
        return " " + [when.from, when.to].map { date($0).formatted(date: .omitted, time: .shortened) }.joined(separator: "–")
    }

    static func date(_ minute: Int) -> Date {
        Calendar.current.date(from: DateComponents(year: 2001, month: 1, day: 1, hour: minute / 60, minute: minute % 60)) ?? Date()
    }

    // MARK: Weekdays (1 = Monday)

    /// Place in the lists of the calendar, which start with Sunday.
    private static func index(_ day: Int) -> Int { day % 7 }
    static var week: [Int] { (0..<7).map { (Calendar.current.firstWeekday + 5 + $0) % 7 + 1 } }
    static func letter(_ day: Int) -> String { Calendar.current.veryShortStandaloneWeekdaySymbols[index(day)] }
    static func name(_ day: Int) -> String { Calendar.current.standaloneWeekdaySymbols[index(day)] }
}

extension AppModel {
    /// What a device gets, in a few words; nil when it gets everything.
    func ruleSummary(_ device: MemberRecord) -> String? { rules[device.id].flatMap { RuleText.summary($0, for: device) } }

    /// The other devices with a version that does not know the rules; nil when there are none.
    var devicesWithoutRules: String? {
        let names = otherMembers.filter { GroupRules.isOlder($0.app, than: NearclipNode.firstWithRules) }.map(\.name)
        return names.isEmpty ? nil : names.formatted(.list(type: .and))
    }
}

/// The same line under a device in the list.
struct RuleSummary: View {
    let model: AppModel
    let device: MemberRecord

    var body: some View {
        if let text = model.ruleSummary(device) {
            HStack(alignment: .firstTextBaseline, spacing: 5) {
                Image(systemName: "line.3.horizontal.decrease").accessibilityHidden(true)
                Text(verbatim: text).fixedSize(horizontal: false, vertical: true).accessibilityIdentifier("device.rule")
            }
            .font(.caption)
            .foregroundStyle(.secondary)
        }
    }
}

/// "What this device gets" as a sheet of its own.
struct OwnRuleSettings: View {
    let model: AppModel
    @Environment(\.dismiss) private var dismiss

    var body: some View {
        NavigationStack {
            Form {
                if let me = model.me { DeviceRuleEditor(model: model, device: me) }
            }
            .formStyle(.grouped)
            .navigationTitle(Text(verbatim: model.deviceName))
            #if os(iOS)
            .navigationBarTitleDisplayMode(.inline)
            #endif
            .toolbar { ToolbarItem(placement: .confirmationAction) { Button("Done") { dismiss() }.accessibilityIdentifier("rule.done") } }
        }
        #if os(macOS)
        .frame(width: 440, height: 520)
        #endif
    }
}
