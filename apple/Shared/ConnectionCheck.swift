import dnssd
import NearclipKit
import Network
import SwiftUI

/// One line of the connection check (DESIGN.md §8.7).
struct CheckFinding: Identifiable {
    enum Tone: Int { case problem, hint, update, good }
    enum Fix { case resume, openSettings, turnOnRemote, pair }

    let id: String
    var tone: Tone
    var title: String
    var detail: String?
    var fix: Fix?
}

extension AppModel {
    /// Dials every device and says why one is not connected, most urgent first.
    func checkConnection() async -> [CheckFinding] {
        if settings.paused {
            return [CheckFinding(id: "paused", tone: .problem, title: String(localized: "Syncing is paused on this device"), fix: .resume)]
        }
        async let offline = LocalNetwork.isOffline()
        async let denied = LocalNetwork.isDenied()
        let states = await withCheckedContinuation { done in node.checkConnections { done.resume(returning: $0) } }
        refresh()
        if await offline {
            return [CheckFinding(id: "offline", tone: .problem, title: String(localized: "This device isn’t connected to a network"))]
        }
        var out: [CheckFinding] = []
        if await denied {
            out.append(CheckFinding(id: "local", tone: .problem, title: String(localized: "Nearclip isn’t allowed to use the local network"),
                                    fix: .openSettings))
        }
        for state in states {
            guard let member = otherMembers.first(where: { $0.id == state.id }) else { continue }
            out.append(finding(state, member))
            if let app = member.app, Self.isOlder(app, than: me?.app) {
                out.append(CheckFinding(id: member.id + ".version", tone: .update, title: String(localized: "\(member.name) has Nearclip \(app)"),
                                        detail: String(localized: "Update it there to use everything new.")))
            }
        }
        return out.enumerated().sorted { ($0.element.tone.rawValue, $0.offset) < ($1.element.tone.rawValue, $1.offset) }.map(\.element)
    }

    private func finding(_ check: ConnectionCheck, _ member: MemberRecord) -> CheckFinding {
        let name = member.name
        switch check.state {
        case .connected:
            return CheckFinding(id: member.id, tone: .good, title: name, detail: connectionText(member.id))
        case .waiting:
            return CheckFinding(id: member.id, tone: .hint, title: String(localized: "‘\(name)’ will join by itself the next time it connects."))
        case .pairing:
            return CheckFinding(id: member.id, tone: .problem, title: String(localized: "\(name) needs to be paired again"),
                                detail: String(localized: "It was away when a device was removed, so its key is out of date."), fix: .pair)
        case .blocked:
            return CheckFinding(id: member.id, tone: .problem, title: String(localized: "\(name) is on this network but doesn’t answer"),
                                detail: String(localized: "A firewall or a guest Wi‑Fi may be blocking the connection."))
        case .missing:
            var detail = String(localized: "Open Nearclip on it and connect both devices to the same Wi‑Fi.")
            let suggestRemote = remoteAvailable && !settings.remoteEnabled
            if suggestRemote { detail += " " + String(localized: "On different networks? Turn on Remote connection on both.") }
            return CheckFinding(id: member.id, tone: .hint, title: String(localized: "\(name) wasn’t found"), detail: detail,
                                fix: suggestRemote ? .turnOnRemote : nil)
        }
    }

    /// Compares 1.5 with 1.6; the last number is left out, as the stores do not release on the same day.
    static func isOlder(_ version: String, than own: String?) -> Bool {
        func numbers(_ v: String) -> [Int]? {
            let parts = v.split(separator: ".").prefix(2).map { Int($0) }
            return parts.count == 2 && !parts.contains(nil) ? parts.compactMap { $0 } : nil
        }
        guard let a = numbers(version), let b = own.flatMap(numbers) else { return false }
        return a.lexicographicallyPrecedes(b)
    }
}

enum LocalNetwork {
    static func isOffline() async -> Bool {
        let monitor = NWPathMonitor()
        defer { monitor.cancel() }
        return await firstAnswer(after: 2, otherwise: false) { answer in
            monitor.pathUpdateHandler = { answer($0.status != .satisfied) }
            monitor.start(queue: .global(qos: .userInitiated))
        }
    }

    /// Whether the user turned off local network access for Nearclip: browsing then waits with "policy denied".
    static func isDenied() async -> Bool {
        let browser = NWBrowser(for: .bonjour(type: "_nearclip._tcp", domain: nil), using: NWParameters())
        defer { browser.cancel() }
        return await firstAnswer(after: 1.5, otherwise: false) { answer in
            browser.stateUpdateHandler = { state in
                if case .waiting(.dns(let code)) = state, code == kDNSServiceErr_PolicyDenied { answer(true) }
            }
            browser.start(queue: .global(qos: .userInitiated))
        }
    }

    private static func firstAnswer(after seconds: Double, otherwise: Bool, _ start: (@escaping @Sendable (Bool) -> Void) -> Void) async -> Bool {
        let (stream, continuation) = AsyncStream.makeStream(of: Bool.self)
        start { continuation.yield($0) }
        let timeout = Task {
            try? await Task.sleep(for: .seconds(seconds))
            continuation.finish()
        }
        defer { timeout.cancel() }
        for await answer in stream { return answer }
        return otherwise
    }
}

/// "Check connection": what stands between this device and the others, with a button where one helps.
struct ConnectionCheckView: View {
    let model: AppModel
    /// Opens the settings page for local network access.
    var openSettings: () -> Void
    var pairAgain: () -> Void
    @State private var findings: [CheckFinding]?
    @State private var run = 0
    @Environment(\.dismiss) private var dismiss

    var body: some View {
        NavigationStack {
            List {
                if let findings {
                    if findings.allSatisfy({ $0.tone == .good }) {
                        Label {
                            Text("Everything looks good").font(.headline)
                        } icon: {
                            Image(systemName: "checkmark.circle.fill").foregroundStyle(Brand.online)
                        }
                        .padding(.vertical, 4)
                        .accessibilityIdentifier("check.ok")
                    }
                    ForEach(findings) { row($0) }
                } else {
                    HStack(spacing: 10) {
                        ProgressView().controlSize(.small)
                        Text("Checking…").foregroundStyle(.secondary)
                    }
                    .padding(.vertical, 4)
                }
            }
            .navigationTitle("Check connection")
            #if os(iOS)
            .navigationBarTitleDisplayMode(.inline)
            #endif
            .toolbar {
                ToolbarItem(placement: .confirmationAction) {
                    Button("Done") { dismiss() }.accessibilityIdentifier("check.done")
                }
                ToolbarItem(placement: .cancellationAction) {
                    Button("Check again") { run += 1 }.disabled(findings == nil)
                }
            }
        }
        #if os(macOS)
        .frame(width: 460, height: 380)
        #endif
        .task(id: run) {
            findings = nil
            let result = await model.checkConnection()
            if !Task.isCancelled { findings = result }
        }
    }

    private func row(_ finding: CheckFinding) -> some View {
        HStack(alignment: .top, spacing: 10) {
            Image(systemName: symbol(finding.tone))
                .foregroundStyle(color(finding.tone))
                .padding(.top, 1)
                .accessibilityHidden(true)
            VStack(alignment: .leading, spacing: 4) {
                Text(verbatim: finding.title)
                    .font(.body.weight(.medium))
                    .fixedSize(horizontal: false, vertical: true)
                if let detail = finding.detail {
                    Text(verbatim: detail)
                        .font(.callout)
                        .foregroundStyle(.secondary)
                        .fixedSize(horizontal: false, vertical: true)
                }
                if let fix = finding.fix {
                    Button(title(fix)) { perform(fix) }
                        .buttonStyle(.bordered)
                        .controlSize(.small)
                        .padding(.top, 2)
                }
            }
            Spacer(minLength: 0)
        }
        .padding(.vertical, 4)
        .accessibilityElement(children: .contain)
    }

    private func symbol(_ tone: CheckFinding.Tone) -> String {
        switch tone {
        case .problem: return "xmark.octagon.fill"
        case .hint: return "exclamationmark.triangle.fill"
        case .update: return "arrow.down.circle.fill"
        case .good: return "checkmark.circle.fill"
        }
    }

    private func color(_ tone: CheckFinding.Tone) -> Color {
        switch tone {
        case .problem: return .red
        case .hint, .update: return Brand.warning
        case .good: return Brand.online
        }
    }

    private func title(_ fix: CheckFinding.Fix) -> LocalizedStringKey {
        switch fix {
        case .resume: return "Resume Syncing"
        case .openSettings: return "Open Settings"
        case .turnOnRemote: return "Turn on"
        case .pair: return "Pair again"
        }
    }

    private func perform(_ fix: CheckFinding.Fix) {
        switch fix {
        case .resume:
            model.setPaused(false)
            run += 1
        case .turnOnRemote:
            model.setRemoteEnabled(true)
            run += 1
        case .openSettings:
            openSettings()
        case .pair:
            dismiss()
            pairAgain()
        }
    }
}

/// "82%" with a battery glyph at the end of a connected device's status line (DESIGN.md §8.7).
struct BatteryLabel: View {
    let battery: BatteryStatus
    /// Behind something else on the line.
    var follows = true

    var body: some View {
        HStack(spacing: 3) {
            if follows { Text(verbatim: "·").accessibilityHidden(true) }
            Image(systemName: symbol)
            Text(verbatim: "\(battery.level)%").monospacedDigit()
        }
        .accessibilityElement(children: .ignore)
        .accessibilityLabel(battery.charging ? Text("Charging, \(String(battery.level))%") : Text("Battery \(String(battery.level))%"))
    }

    private var symbol: String {
        if battery.charging { return "battery.100percent.bolt" }
        switch battery.level {
        case ..<13: return "battery.0percent"
        case ..<38: return "battery.25percent"
        case ..<63: return "battery.50percent"
        case ..<88: return "battery.75percent"
        default: return "battery.100percent"
        }
    }
}
