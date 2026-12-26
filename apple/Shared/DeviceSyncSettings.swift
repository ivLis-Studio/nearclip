import NearclipKit
import SwiftUI

struct DeviceSyncSettings: View {
    let model: AppModel
    let member: MemberRecord
    @State private var policy = SyncPolicy()
    /// One of the switches between the two devices was off when this opened.
    @State private var isLimited = false
    @Environment(\.dismiss) private var dismiss
    var body: some View {
        NavigationStack {
            Form {
                if model.route(member.id) == .nearby {
                    Section { Label("Files and larger images follow once both share a network.", systemImage: "wave.3.right").foregroundStyle(.secondary) }
                }
                Section {
                    Toggle("Send to this device", isOn: $policy.send).accessibilityIdentifier("policy.send")
                    Toggle("Receive from this device", isOn: $policy.receive).accessibilityIdentifier("policy.receive")
                } header: { Text("Direction") }
                // From before the rules: only between these two devices. Kept for who uses it (DESIGN.md §9.12).
                if isLimited {
                    Section {
                        Toggle("Include images", isOn: $policy.images).accessibilityIdentifier("policy.images")
                        Toggle("Include verification codes", isOn: $policy.codes).accessibilityIdentifier("policy.codes")
                    } header: { Text("Content") } footer: {
                        Text("Applies to live copies and history sync. Verification codes expire after 3 minutes.")
                    }
                }
                DeviceRuleEditor(model: model, device: member)
            }
            .formStyle(.grouped)
            .navigationTitle(member.name)
            #if os(iOS)
            .navigationBarTitleDisplayMode(.inline)
            #endif
            .toolbar { ToolbarItem(placement: .confirmationAction) { Button("Done") { dismiss() }.accessibilityIdentifier("policy.done") } }
        }
        .onAppear {
            policy = model.node.policy(for: member.id)
            isLimited = !policy.images || !policy.codes
        }
        .onChange(of: policy) { _, p in model.node.setPolicy(p, for: member.id); model.onPolicyChanged?() }
        #if os(macOS)
        .frame(width: 440, height: 560)
        #endif
    }
}
