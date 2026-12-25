import Foundation
import NearclipKit
import Observation
#if os(iOS)
import UIKit
#endif

/// The folder the user chose for files from other devices (DESIGN.md §9.13). A file that arrived is written there and then
/// leaves Nearclip. When that does not work it stays in Nearclip, and goes there once the folder works again.
@MainActor
@Observable
final class ReceivedFilesFolder {
    @ObservationIgnored private let node: NearclipNode
    @ObservationIgnored private let settings: AppSettings
    /// How the folder is called; nil while received files stay in Nearclip.
    private(set) var name: String?
    /// The last file could not be written there.
    private(set) var isMissing = false
    /// The folder with access to it, once it was needed.
    @ObservationIgnored private var url: URL?
    @ObservationIgnored private var task: Task<Void, Never>?
    /// Files that could not be written. They are tried again when the folder may be back.
    @ObservationIgnored private var failed = Set<String>()
    @ObservationIgnored private var files: [FileTransfer] = []

    init(node: NearclipNode, settings: AppSettings) {
        self.node = node
        self.settings = settings
        name = settings.filesFolder == nil ? nil : settings.filesFolderName
    }

    // MARK: Choosing

    /// `folder`: from the system's dialog, which gives access to it.
    func choose(_ folder: URL) {
        let access = folder.startAccessingSecurityScopedResource()
        guard let bookmark = Self.bookmark(of: folder) else {
            if access { folder.stopAccessingSecurityScopedResource() }
            return
        }
        // Files that were waiting for the last folder go to the new one.
        if settings.filesFolder == nil { settings.filesFolderSince = Double(nowMs()) }
        forget()
        settings.filesFolder = bookmark
        settings.filesFolderName = Self.name(of: folder)
        name = settings.filesFolderName
        url = folder
        tryAgain(files)
    }

    /// Received files stay in Nearclip from now on.
    func remove() {
        forget()
        settings.filesFolder = nil
        name = nil
    }

    /// How the user knows a folder.
    static func name(of folder: URL) -> String {
        let name = (try? folder.resourceValues(forKeys: [.localizedNameKey]))?.localizedName ?? folder.lastPathComponent
        #if os(iOS)
        // "On My iPhone" and "iCloud Drive" in the Files app are folders with technical names.
        if name == "File Provider Storage" { return UIDevice.current.localizedModel }
        if name == "com~apple~CloudDocs" { return "iCloud Drive" }
        #endif
        return name
    }

    private func forget() {
        url?.stopAccessingSecurityScopedResource()
        url = nil
        failed = []
        isMissing = false
    }

    // MARK: Writing

    /// Writes what arrived since the folder was chosen and is still in Nearclip.
    func update(_ transfers: [FileTransfer]) {
        files = transfers
        guard name != nil, task == nil, let next = transfers.first(where: isDue) else { return }
        task = Task { [weak self] in
            await self?.save(next)
            guard let self else { return }
            self.task = nil
            self.update(self.files)
        }
    }

    /// The folder may be back: a disk was connected, or the app opens again.
    func tryAgain(_ transfers: [FileTransfer]) {
        failed = []
        update(transfers)
    }

    private func isDue(_ file: FileTransfer) -> Bool {
        #if os(macOS)
        // Files copied on another computer go to the clipboard (PROTOCOL.md §12.7).
        guard file.batch == nil else { return false }
        #endif
        guard file.inLibrary, !failed.contains(file.id), let arrived = file.arrived else { return false }
        return arrived.timeIntervalSince1970 * 1000 >= settings.filesFolderSince
    }

    private func save(_ file: FileTransfer) async {
        guard let bookmark = settings.filesFolder else { return }
        let node = node, known = url
        let (folder, place) = await Task.detached(priority: .utility) { () -> (URL?, URL?) in
            guard let folder = known ?? Self.resolve(bookmark) else { return (nil, nil) }
            return (folder, try? Self.write(file, from: node, to: folder))
        }.value
        if let place {
            node.markFileSaved(file.id, to: place.path)
            files = node.fileTransferList()
        }
        // Another folder was chosen in the meantime.
        guard settings.filesFolder == bookmark else {
            if known == nil { folder?.stopAccessingSecurityScopedResource() }
            return
        }
        if place != nil {
            url = folder
            // A bookmark gets old when its folder moves.
            if known == nil, let folder, let fresh = Self.bookmark(of: folder) { settings.filesFolder = fresh }
            // It works, so whatever did not work before may go there, too.
            isMissing = false
            failed = []
        } else {
            folder?.stopAccessingSecurityScopedResource()
            url = nil
            isMissing = true
            failed.insert(file.id)
        }
    }

    nonisolated private static func bookmark(of folder: URL) -> Data? {
        #if os(macOS)
        if let bookmark = try? folder.bookmarkData(options: .withSecurityScope) { return bookmark }
        #endif
        return try? folder.bookmarkData()
    }

    /// The folder of a bookmark, with access to it. A disk that is not there takes a while, so not on the main thread.
    nonisolated private static func resolve(_ bookmark: Data) -> URL? {
        var stale = false
        #if os(macOS)
        let folder = (try? URL(resolvingBookmarkData: bookmark, options: [.withSecurityScope, .withoutMounting], bookmarkDataIsStale: &stale))
            ?? (try? URL(resolvingBookmarkData: bookmark, options: .withoutMounting, bookmarkDataIsStale: &stale))
        #else
        let folder = try? URL(resolvingBookmarkData: bookmark, bookmarkDataIsStale: &stale)
        #endif
        _ = folder?.startAccessingSecurityScopedResource()
        return folder
    }

    /// Writes a file completely before it appears in the folder, under a name nothing there has. Nothing is overwritten.
    nonisolated private static func write(_ file: FileTransfer, from node: NearclipNode, to folder: URL) throws -> URL {
        let manager = FileManager.default
        guard (try folder.resourceValues(forKeys: [.isDirectoryKey])).isDirectory == true else { throw CocoaError(.fileNoSuchFile) }
        let scratch = (try? manager.url(for: .itemReplacementDirectory, in: .userDomainMask, appropriateFor: folder, create: true))
            ?? manager.temporaryDirectory.appendingPathComponent("nearclip-received-" + UUID().uuidString, isDirectory: true)
        try manager.createDirectory(at: scratch, withIntermediateDirectories: true)
        defer { try? manager.removeItem(at: scratch) }
        let draft = scratch.appendingPathComponent(file.name)
        try node.exportReceivedFile(file.id, to: draft)
        // It is the user's file now, like one that was downloaded.
        try? manager.setAttributes([.posixPermissions: 0o644], ofItemAtPath: draft.path)
        for number in 1..<10_000 {
            let place = folder.appendingPathComponent(number == 1 ? file.name : numbered(file.name, number))
            guard !manager.fileExists(atPath: place.path) else { continue }
            do {
                try move(draft, to: place)
                return place
            } catch let error as CocoaError where error.code == .fileWriteFileExists {
                continue
            }
        }
        throw CocoaError(.fileWriteFileExists)
    }

    /// "Report (2).pdf"
    nonisolated static func numbered(_ name: String, _ number: Int) -> String {
        let name = name as NSString, ending = name.pathExtension
        return ending.isEmpty || name.deletingPathExtension.isEmpty ? "\(name) (\(number))" : "\(name.deletingPathExtension) (\(number)).\(ending)"
    }

    /// Coordinated, because the folder can belong to a cloud drive.
    nonisolated private static func move(_ draft: URL, to place: URL) throws {
        var coordination: NSError?, failure: Error?
        NSFileCoordinator().coordinate(writingItemAt: place, options: [], error: &coordination) { place in
            do { try FileManager.default.moveItem(at: draft, to: place) } catch { failure = error }
        }
        if let error = failure ?? coordination { throw error }
    }

    // MARK: Opening

    /// The folder, for a button that opens it.
    func open() async -> URL? {
        guard let bookmark = settings.filesFolder else { return nil }
        if url == nil { url = await Task.detached { Self.resolve(bookmark) }.value }
        return url
    }

    /// A file that was saved here, if it is still where it was.
    func find(_ file: FileTransfer) async -> URL? {
        guard let path = file.savedTo.map({ URL(fileURLWithPath: $0) }) else { return nil }
        // The path of a folder outside the app can change; the bookmark still finds it.
        let places = [await open()?.appendingPathComponent(path.lastPathComponent), path].compactMap { $0 }
        return places.first { FileManager.default.fileExists(atPath: $0.path) }
    }
}
