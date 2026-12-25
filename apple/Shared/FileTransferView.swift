import NearclipKit
import SwiftUI
import UniformTypeIdentifiers
#if os(macOS)
import AppKit
#else
import QuickLook
import UIKit
#endif

struct FileTransferView: View {
    let model: AppModel
    @Environment(\.dismiss) private var dismiss
    var onClose: (() -> Void)? = nil
    @State private var destination: String?
    @State private var pickingFile = false
    @State private var busy = false
    @State private var exported: ExportedFile?
    @State private var message: String?
    @State private var confirmingDelete: FileTransfer?
    #if os(iOS)
    @State private var preview: URL?
    #endif

    var body: some View {
        NavigationStack {
            List {
                if !model.otherMembers.isEmpty {
                    Picker("Destination device", selection: $destination) {
                        Text("Choose a device").tag(nil as String?)
                        ForEach(model.otherMembers) { member in
                            Text(member.name).tag(Optional(member.id))
                        }
                    }
                }
                Button("Send a file…", systemImage: "paperplane") { pickingFile = true }
                    .disabled(busy || model.settings.paused || destination == nil)
                if busy { ProgressView("Preparing file…") }
                if let message { Text(message).foregroundStyle(.secondary) }
                if model.fileTransfers.isEmpty {
                    ContentUnavailableView("No transfers", systemImage: "arrow.left.arrow.right",
                                           description: Text("Incoming requests and sent files appear here."))
                }
                // A batch of copied files waiting for the user is answered as a whole (PROTOCOL.md §12.7).
                let batches = Self.offeredBatches(model.fileTransfers)
                if !batches.isEmpty {
                    Section { ForEach(batches) { batchRow($0) } }
                }
                let transfers = model.fileTransfers.filter { $0.hidden != true && !($0.batch != nil && !$0.outgoing && $0.status == .offered) }
                let library = model.fileTransfers.filter(\.inLibrary)
                if !transfers.isEmpty {
                    Section("Transfers") { ForEach(transfers) { transferRow($0, library: false) } }
                }
                if !library.isEmpty {
                    Section("Received files") { ForEach(library) { transferRow($0, library: true) } }
                }
            }
            .navigationTitle("Transfers")
            .toolbar {
                ToolbarItem(placement: .confirmationAction) { Button("Done") { if let onClose { onClose() } else { dismiss() } } }
            }
        }
        .alert("Delete this file?", isPresented: Binding(get: { confirmingDelete != nil },
                    set: { if !$0 { confirmingDelete = nil } }), presenting: confirmingDelete) { item in
            Button("Delete file", role: .destructive) {
                if !model.node.deleteReceivedFile(item.id) { message = String(localized: "Couldn’t delete the file.") }
            }
            Button("Cancel", role: .cancel) {}
        } message: { item in
            Text("The copy stored in Nearclip will be deleted from this device.")
        }
        .onAppear {
            if destination == nil && model.otherMembers.count == 1 { destination = model.otherMembers.first?.id }
        }
        .fileImporter(isPresented: $pickingFile, allowedContentTypes: [.item]) { result in
            guard let peer = model.otherMembers.first(where: { $0.id == destination }) else { return }
            switch result {
            case .success(let url): queue(url, peer: peer)
            case .failure: message = String(localized: "Couldn’t open the file.")
            }
        }
        #if os(macOS)
        .frame(minWidth: 360, idealWidth: 420, minHeight: 420)
        #else
        .sheet(item: $exported, onDismiss: removeExports) { file in
            FileExportPicker(url: file.url) { _ in exported = nil }
                .ignoresSafeArea()
        }
        .quickLookPreview($preview)
        #endif
    }

    @ViewBuilder
    private func transferRow(_ item: FileTransfer, library: Bool) -> some View {
        VStack(alignment: .leading, spacing: 7) {
            Label(item.name, systemImage: item.outgoing ? "arrow.up.doc" : "arrow.down.doc")
                .font(.body.weight(.medium))
                .lineLimit(1)
            Text(model.deviceName(item.peer) + " · " + ByteCountFormatter.string(fromByteCount: item.size, countStyle: .file))
                .font(.caption)
                .foregroundStyle(.secondary)
            if item.status == .active, item.size > 0 {
                ProgressView(value: Double(item.bytes), total: Double(item.size))
                Text(ByteCountFormatter.string(fromByteCount: item.bytes, countStyle: .file) + " / " +
                     ByteCountFormatter.string(fromByteCount: item.size, countStyle: .file))
                    .font(.caption2.monospacedDigit())
                    .foregroundStyle(.secondary)
            }
            if let place = item.savedTo {
                savedLine(item, folder: ReceivedFilesFolder.name(of: URL(fileURLWithPath: place).deletingLastPathComponent()))
            } else {
                Text(status(item)).font(.caption).foregroundStyle(.secondary)
            }
            HStack {
                if !item.outgoing && item.status == .offered {
                    Button(item.waitReason == "wifi" ? "Receive now" : "Accept") { accept(item) }
                    Button("Decline") { model.node.declineOrCancelFile(item.id) }
                } else if !item.terminal {
                    if item.waitReason == "wifi" { Button("Receive now") { accept(item) } }
                    Button("Cancel") { model.node.declineOrCancelFile(item.id) }
                } else {
                    #if os(macOS)
                    if item.savedTo != nil { Button("Show in Finder") { show(item) } }
                    #endif
                    if library {
                        Button("Save as…") { save(item) }.disabled(busy)
                        Button("Delete file", role: .destructive) { confirmingDelete = item }.disabled(busy)
                    }
                    if item.outgoing && item.status == .failed {
                        Button("Try again") {
                            if !model.node.retryFile(item.id) { message = String(localized: "Couldn’t restart the transfer.") }
                        }
                    }
                    if !library {
                        Button("Hide from transfers") { model.node.removeFinishedFile(item.id) }
                    }
                }
            }
            .buttonStyle(.bordered)
            .controlSize(.small)
        }
        .padding(.vertical, 4)
        .modifier(FileDrag(provider: library ? { dragProvider(item) } : nil))
    }

    private func accept(_ item: FileTransfer) {
        if !model.node.acceptFile(item.id) { message = String(localized: "Couldn’t accept the file. Check available storage and sync settings.") }
    }

    /// "Saved to Downloads": the file is in the folder the user chose (DESIGN.md §9.13). A phone opens it from here.
    @ViewBuilder
    private func savedLine(_ item: FileTransfer, folder: String) -> some View {
        #if os(macOS)
        Text("Saved to \(folder)").font(.caption).foregroundStyle(.secondary)
        #else
        Button { show(item) } label: {
            HStack(spacing: 4) {
                Text("Saved to \(folder)").multilineTextAlignment(.leading)
                Image(systemName: "arrow.up.forward").imageScale(.small).accessibilityHidden(true)
            }
            .font(.caption)
        }
        .buttonStyle(.borderless)
        .tint(Brand.iris)
        .accessibilityIdentifier("transfer.open")
        #endif
    }

    private func show(_ item: FileTransfer) {
        Task {
            guard let url = await model.filesFolder.find(item) else {
                message = String(localized: "Couldn’t open the file.")
                return
            }
            #if os(macOS)
            NSWorkspace.shared.activateFileViewerSelecting([url])
            #else
            preview = url
            #endif
        }
    }

    struct OfferedBatch: Identifiable {
        let id: String
        let peer: String
        let count: Int
        let total: Int64
        /// It comes by itself on another connection (PROTOCOL.md §14.6).
        let waitsForWifi: Bool
    }

    static func offeredBatches(_ items: [FileTransfer]) -> [OfferedBatch] {
        let offered = items.filter { !$0.outgoing && $0.status == .offered && $0.batch != nil }
        return Dictionary(grouping: offered, by: { $0.batch! }).compactMap { batch, files in
            guard let first = files.first else { return nil }
            return OfferedBatch(id: batch, peer: first.peer, count: first.batchCount ?? files.count,
                                total: first.batchTotal ?? files.reduce(0) { $0 + $1.size }, waitsForWifi: files.allSatisfy { $0.waitReason == "wifi" })
        }.sorted { $0.id < $1.id }
    }

    /// "3 files copied on MacBook Pro · 45 MB" with Receive and Decline.
    private func batchRow(_ batch: OfferedBatch) -> some View {
        let name = model.deviceName(batch.peer)
        let size = ByteCountFormatter.string(fromByteCount: batch.total, countStyle: .file)
        return VStack(alignment: .leading, spacing: 7) {
            Label {
                Text(verbatim: batch.count == 1 ? String(localized: "1 file copied on \(name) · \(size)")
                                                : String(localized: "\(batch.count) files copied on \(name) · \(size)"))
            } icon: {
                Image(systemName: "doc.on.doc")
            }
            .font(.body.weight(.medium))
            if batch.waitsForWifi { Text("Waiting for Wi-Fi").font(.caption).foregroundStyle(.secondary) }
            HStack {
                Button(batch.waitsForWifi ? "Receive now" : "Receive") {
                    if !model.acceptBatch(batch.id) {
                        message = String(localized: "Couldn’t accept the file. Check available storage and sync settings.")
                    }
                }
                .accessibilityIdentifier("batch.receive")
                Button("Decline") { model.declineBatch(batch.id) }
                    .accessibilityIdentifier("batch.decline")
            }
            .buttonStyle(.bordered)
            .controlSize(.small)
        }
        .padding(.vertical, 4)
    }

    /// A received file dragged into another app: exported when it is dropped (DESIGN.md §7.1).
    private func dragProvider(_ item: FileTransfer) -> NSItemProvider {
        let node = model.node
        let provider = NSItemProvider()
        provider.suggestedName = item.name
        let type = UTType(filenameExtension: (item.name as NSString).pathExtension) ?? .data
        provider.registerFileRepresentation(forTypeIdentifier: type.identifier, fileOptions: [], visibility: .all) { done in
            let folder = FileManager.default.temporaryDirectory.appendingPathComponent("nearclip-drag/" + UUID().uuidString, isDirectory: true)
            do {
                try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
                let url = folder.appendingPathComponent(item.name)
                try node.exportReceivedFile(item.id, to: url)
                done(url, false, nil)
            } catch {
                done(nil, false, error)
            }
            return nil
        }
        return provider
    }

    private func status(_ item: FileTransfer) -> LocalizedStringKey {
        switch item.waitReason {
        case "policy": return "Paused by this device’s sync settings"
        case "peer_policy": return "Paused on the other device"
        case "stalled": return "Checking the connection…"
        case "wifi": return "Waiting for Wi-Fi"
        default: break
        }
        switch item.status {
        case .waiting:
            if !model.online.contains(item.peer) { return "Waiting for the device" }
            if model.node.supportsFiles(item.peer) == false { return "Update Nearclip on the other device" }
            return "Waiting for acceptance"
        case .offered: return "Waiting for your approval"
        case .active: return model.online.contains(item.peer) && !model.settings.paused ? "Transferring…" : "Will resume when connected"
        case .completed: return "Received"
        case .declined: return "Declined"
        case .cancelled: return "Cancelled"
        case .failed: return "Transfer failed"
        }
    }

    private func queue(_ url: URL, peer: MemberRecord) {
        let node = model.node
        busy = true
        message = nil
        Task {
            let success = await Task.detached(priority: .userInitiated) {
                let scoped = url.startAccessingSecurityScopedResource()
                defer { if scoped { url.stopAccessingSecurityScopedResource() } }
                return (try? node.queueFile(url, to: peer.id)) != nil
            }.value
            busy = false
            if !success { message = String(localized: "Couldn’t send the file. Check storage and whether the other device supports file transfers.") }
        }
    }

    private func save(_ item: FileTransfer) {
        #if os(macOS)
        let panel = NSSavePanel()
        panel.nameFieldStringValue = item.name
        panel.begin { result in
            if result == .OK, let destination = panel.url { export(item, to: destination, share: false) }
        }
        #else
        let directory = FileManager.default.temporaryDirectory.appendingPathComponent("nearclip-export/" + UUID().uuidString, isDirectory: true)
        do {
            try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
            export(item, to: directory.appendingPathComponent(item.name), share: true)
        } catch { message = String(localized: "Couldn’t save the file.") }
        #endif
    }

    private func export(_ item: FileTransfer, to destination: URL, share: Bool) {
        busy = true
        let node = model.node
        Task {
            let success = await Task.detached(priority: .userInitiated) {
                let access = destination.startAccessingSecurityScopedResource()
                defer { if access { destination.stopAccessingSecurityScopedResource() } }
                return (try? node.exportReceivedFile(item.id, to: destination)) != nil
            }.value
            busy = false
            if !success {
                if share { try? FileManager.default.removeItem(at: destination.deletingLastPathComponent()) }
                message = String(localized: "Couldn’t save the file.")
            } else if share {
                exported = ExportedFile(url: destination)
            }
        }
    }

    #if os(iOS)
    private func removeExports() {
        let url = FileManager.default.temporaryDirectory.appendingPathComponent("nearclip-export", isDirectory: true)
        try? FileManager.default.removeItem(at: url)
    }
    #endif

}

#if os(iOS)
/// The system's dialog for where a file goes. `onFinish` tells whether it went anywhere.
struct FileExportPicker: UIViewControllerRepresentable {
    let url: URL
    var moves = false
    let onFinish: (Bool) -> Void

    final class Coordinator: NSObject, UIDocumentPickerDelegate {
        let onFinish: (Bool) -> Void
        init(_ onFinish: @escaping (Bool) -> Void) { self.onFinish = onFinish }
        func documentPicker(_ controller: UIDocumentPickerViewController, didPickDocumentsAt urls: [URL]) { onFinish(!urls.isEmpty) }
        func documentPickerWasCancelled(_ controller: UIDocumentPickerViewController) { onFinish(false) }
    }

    func makeCoordinator() -> Coordinator { Coordinator(onFinish) }
    func makeUIViewController(context: Context) -> UIDocumentPickerViewController {
        let picker = UIDocumentPickerViewController(forExporting: [url], asCopy: !moves)
        picker.delegate = context.coordinator
        return picker
    }
    func updateUIViewController(_ uiViewController: UIDocumentPickerViewController, context: Context) {}
}
#endif

private struct ExportedFile: Identifiable {
    let url: URL
    var id: URL { url }
}

/// Received files can be dragged into other apps.
private struct FileDrag: ViewModifier {
    let provider: (() -> NSItemProvider)?

    func body(content: Content) -> some View {
        if let provider { content.onDrag(provider) } else { content }
    }
}

struct SendClipMenu: View {
    let model: AppModel
    let item: ClipItem

    var body: some View {
        if !item.clip.clip.isCode && !model.otherMembers.isEmpty {
            Menu("Send to Device", systemImage: "paperplane") {
                ForEach(model.otherMembers) { peer in
                    Button(peer.name) { model.send(item, to: peer.id) }
                }
            }
            .disabled(model.settings.paused)
        }
    }
}
