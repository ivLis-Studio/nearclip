import SwiftUI

/// What the QR code in an image offers: its content, and its address when it is one (DESIGN.md §9.8). Nothing opens by itself.
struct QRActions: View {
    let model: AppModel
    let item: ClipItem
    var open: (URL) -> Void

    var body: some View {
        if model.qrContent(item) != nil {
            Button("Copy QR code content", systemImage: "qrcode") { model.copyQRContent(item) }
                .accessibilityIdentifier("qr.copy")
            if let link = model.qrLink(item) {
                Button(action: { open(link) }) { Label("Open \(link.host() ?? link.absoluteString) from the QR code", systemImage: "safari") }
                    .accessibilityIdentifier("qr.open")
            }
        }
    }
}
