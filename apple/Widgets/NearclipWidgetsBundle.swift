import SwiftUI
import WidgetKit

/// The "Recent" widget and the "Send clipboard" control (DESIGN.md §7.4).
@main
struct NearclipWidgets: WidgetBundle {
    var body: some Widget {
        RecentWidget()
        if #available(iOS 18.0, *) {
            SendClipboardControl()
        }
    }
}
