import AppIntents
import SwiftUI
import WidgetKit

/// "Send clipboard" for Control Center, the Lock Screen and the Action button (DESIGN.md §7.4): opens Nearclip, which
/// sends the clipboard (SendClipboardIntent).
@available(iOS 18.0, *)
struct SendClipboardControl: ControlWidget {
    static let kind = "studio.ivlis.nearclip.send-clipboard"

    var body: some ControlWidgetConfiguration {
        StaticControlConfiguration(kind: Self.kind) {
            ControlWidgetButton(action: SendClipboardIntent()) {
                Label {
                    Text("Send clipboard", bundle: .widget)
                } icon: {
                    Image(systemName: "arrow.up.doc.on.clipboard")
                }
            }
        }
        .displayName(LocalizedStringResource("Send clipboard"))
        .description(LocalizedStringResource("Opens Nearclip and sends what you copied to your devices."))
    }
}
