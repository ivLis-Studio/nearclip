import NearclipKit
import SwiftUI
import UniformTypeIdentifiers

extension UTType {
    /// A .nearclip file (DESIGN.md §9.11). The app declares the type in its Info.plist.
    static let nearclipBackup = UTType(exportedAs: "studio.ivlis.nearclip.backup", conformingTo: .data)
}

/// "Back up…" and "Restore…" in the History settings (DESIGN.md §9.11).
struct BackupSettings: View {
    let model: AppModel

    var body: some View {
        Section {
            Button("Back up…") { open(.backup) }
                .disabled(model.items.isEmpty)
                .accessibilityIdentifier("backup.create")
                #if os(macOS)
                .settingsDialogs(model)
                #endif
            Button("Restore…") { open(.chooseBackup) }
                .accessibilityIdentifier("backup.restore")
        } header: {
            Text("Backup")
        } footer: {
            Text("Keeps history and pinned items in one file, locked with a password.")
        }
    }

    private func open(_ dialog: SettingsDialog) { Task { if await model.confirmOwner() { model.settingsDialog = dialog } } }
}

/// What the sections of Settings open: for backups (DESIGN.md §9.11) and to choose the folder for received files (§9.13).
enum SettingsDialog: Equatable {
    case backup, chooseBackup, chooseFolder
    case restore(BackupSource)
}

extension View {
    /// Shows the dialogs of the sections. They need one view that stays: what is attached to a section is attached to each of its rows,
    /// and a list only keeps the rows on screen. On iOS that is the whole form, on a Mac the row that opens them.
    func settingsDialogs(_ model: AppModel) -> some View { modifier(SettingsDialogs(model: model)) }
}

private struct SettingsDialogs: ViewModifier {
    let model: AppModel

    func body(content: Content) -> some View {
        // Also by its ending, for a system that has not learned the type yet.
        let backups = [.nearclipBackup] + UTType.types(tag: "nearclip", tagClass: .filenameExtension, conformingTo: nil)
        content
            .sheet(isPresented: showing(.backup)) { BackupSheet(model: model) }
            .sheet(item: Binding(get: { source }, set: { if $0 == nil, source != nil { model.settingsDialog = nil } })) { RestoreSheet(model: model, source: $0) }
            // One for both: of two on the same view only the last one works.
            .fileImporter(isPresented: showing(.chooseBackup, .chooseFolder), allowedContentTypes: model.settingsDialog == .chooseFolder ? [.folder] : backups) { result in
                guard case .success(let url) = result else { return }
                if url.hasDirectoryPath { model.filesFolder.choose(url) } else { model.settingsDialog = .restore(BackupSource(url: url)) }
            }
    }

    private var source: BackupSource? { if case .restore(let source) = model.settingsDialog { return source } else { return nil } }

    /// Closing one of them leaves the next one alone, whichever comes first.
    private func showing(_ dialogs: SettingsDialog...) -> Binding<Bool> {
        Binding(get: { model.settingsDialog.map(dialogs.contains) ?? false }, set: { if !$0, let open = model.settingsDialog, dialogs.contains(open) { model.settingsDialog = nil } })
    }
}

/// A backup file the user opened.
struct BackupSource: Identifiable, Hashable {
    let url: URL
    var id: URL { url }
}

/// Work on a backup that runs on another thread and can be stopped.
@MainActor
@Observable
private final class BackupWork {
    private(set) var progress = 0.0
    @ObservationIgnored private var task: Task<Void, Never>?

    /// `work` gets a function to tell how far it is. `done` is not called when the work was stopped.
    func run<T: Sendable>(_ work: @escaping @Sendable (@escaping (Double) -> Void) throws -> T, done: @escaping @MainActor (Result<T, Error>) -> Void) {
        progress = 0
        let running = Task.detached(priority: .userInitiated) { [weak self] in
            var shown = 0.0
            return try work { now in
                // A thousand small items would only keep the main thread busy.
                guard now - shown >= 0.01 || now >= 1 else { return }
                shown = now
                Task { @MainActor in self?.progress = now }
            }
        }
        task = Task {
            let result = await withTaskCancellationHandler { await running.result } onCancel: { running.cancel() }
            if !Task.isCancelled { done(result) }
        }
    }

    func stop() { task?.cancel() }
}

/// How the lines and buttons of both sheets are laid out.
private struct BackupForm<Content: View, Buttons: ToolbarContent>: View {
    let title: LocalizedStringKey
    /// False when there is nothing left to cancel.
    let canCancel: Bool
    @ViewBuilder let content: Content
    @ToolbarContentBuilder let buttons: Buttons
    let cancel: () -> Void

    var body: some View {
        NavigationStack {
            Form { content }
                .formStyle(.grouped)
                .navigationTitle(title)
                #if os(iOS)
                .navigationBarTitleDisplayMode(.inline)
                #endif
                .toolbar {
                    if canCancel { ToolbarItem(placement: .cancellationAction) { Button("Cancel", action: cancel).accessibilityIdentifier("backup.cancel") } }
                    buttons
                }
        }
        #if os(macOS)
        .frame(width: 420, height: 340)
        #endif
    }
}

private struct BackupProgress: View {
    let title: LocalizedStringKey
    let value: Double

    var body: some View {
        ProgressView(value: value) { Text(title) }
            .tint(Brand.iris)
            .padding(.vertical, 6)
            .accessibilityIdentifier("backup.progress")
    }
}

private struct BackupMessage: View {
    enum Tone { case good, bad }
    let text: String
    let tone: Tone

    var body: some View {
        Label {
            Text(verbatim: text).fixedSize(horizontal: false, vertical: true)
        } icon: {
            Image(systemName: tone == .good ? "checkmark.circle.fill" : "exclamationmark.triangle.fill")
                .foregroundStyle(tone == .good ? Brand.online : Brand.warning)
                .accessibilityHidden(true)
        }
        .padding(.vertical, 4)
        .accessibilityElement(children: .combine)
        .accessibilityIdentifier("backup.message")
    }
}

/// A password, what goes into the backup, and then the system's save dialog.
struct BackupSheet: View {
    let model: AppModel
    @Environment(\.dismiss) private var dismiss
    @State private var password = ""
    @State private var again = ""
    @State private var includeImages = true
    @State private var phase = Phase.asking
    @State private var work = BackupWork()
    /// What there is to back up, with images and without.
    @State private var contents: (all: [StoredClip], texts: [StoredClip]) = ([], [])
    /// iOS: the finished file, until the user has said where it goes.
    @State private var draft: BackupSource?
    @State private var savedItems = 0
    @FocusState private var focused: Bool

    private enum Phase: Equatable {
        case asking, running, failed
        case done(String)
    }

    static let shortestPassword = 8
    private var isLongEnough: Bool { password.count >= Self.shortestPassword }
    private var isDone: Bool { if case .done = phase { return true } else { return false } }

    var body: some View {
        BackupForm(title: "Backup", canCancel: !isDone) {
            switch phase {
            case .running: BackupProgress(title: "Backing up…", value: work.progress)
            case .done(let text): BackupMessage(text: text, tone: .good)
            case .asking, .failed: question
            }
        } buttons: {
            ToolbarItem(placement: .confirmationAction) {
                if isDone {
                    Button("Done") { dismiss() }.accessibilityIdentifier("backup.done")
                } else {
                    Button("Save", action: save)
                        .disabled(phase == .running || !isLongEnough || password != again)
                        .accessibilityIdentifier("backup.save")
                }
            }
        } cancel: {
            work.stop()
            dismiss()
        }
        .interactiveDismissDisabled(phase == .running)
        .onAppear {
            contents = (NearclipNode.backupItems(of: model.history), NearclipNode.backupItems(of: model.history, includeImages: false))
            focused = true
        }
        #if os(iOS)
        .sheet(item: $draft) { file in
            FileExportPicker(url: file.url, moves: true) { saved in
                draft = nil
                discard(file.url)
                phase = saved ? .done(Self.doneText(savedItems)) : .asking
            }
            .ignoresSafeArea()
        }
        #endif
    }

    private static func doneText(_ items: Int) -> String { String(localized: "Backup saved · Items: \(String(items))") }

    @ViewBuilder
    private var question: some View {
        let images = contents.all.reduce(0) { $0 + Int64($1.clip.isImage ? $1.clip.size ?? 0 : 0) }, items = includeImages ? contents.all : contents.texts
        if phase == .failed { BackupMessage(text: String(localized: "Couldn’t save the backup."), tone: .bad) }
        Section {
            SecureField("Password", text: $password)
                .focused($focused)
                .accessibilityIdentifier("backup.password")
            SecureField("Repeat password", text: $again)
                .onSubmit { if isLongEnough && password == again { save() } }
                .accessibilityIdentifier("backup.repeat")
        } footer: {
            VStack(alignment: .leading, spacing: 4) {
                // Not before the user is through with the second one.
                if !again.isEmpty, !password.hasPrefix(again) || (again.count >= password.count && again != password) {
                    Text("The passwords are different.").foregroundStyle(.red).accessibilityIdentifier("backup.mismatch")
                }
                Text("At least 8 characters. Nobody can open the backup without it, so keep it safe.")
            }
        }
        Section {
            if images > 0 {
                Toggle("Include images (\(StorageSection.size(images)))", isOn: $includeImages).accessibilityIdentifier("backup.images")
            }
            Text("Items: \(String(items.count)) · Pinned: \(String(items.filter(\.pinned).count))").foregroundStyle(.secondary)
        }
    }

    /// "Nearclip 2026-12-25.nearclip"
    private var fileName: String { "Nearclip " + Date().formatted(Date.ISO8601FormatStyle(timeZone: .current).year().month().day()) + ".nearclip" }

    private func save() {
        #if os(macOS)
        let panel = NSSavePanel()
        panel.nameFieldStringValue = fileName
        panel.allowedContentTypes = [.nearclipBackup]
        panel.begin { result in
            if result == .OK, let url = panel.url { write(to: url) }
        }
        #else
        // The dialog takes a finished file and moves it to where the user wants it.
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent("nearclip-backup/" + UUID().uuidString, isDirectory: true)
        try? FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        write(to: folder.appendingPathComponent(fileName))
        #endif
    }

    private func write(to url: URL) {
        phase = .running
        let node = model.node, password = password, images = includeImages
        work.run { try node.writeBackup(to: url, password: password, includeImages: images, progress: $0) } done: { result in
            switch result {
            case .success(let made):
                #if os(macOS)
                phase = .done(Self.doneText(made.clips))
                #else
                savedItems = made.clips
                draft = BackupSource(url: url)
                #endif
            case .failure:
                phase = .failed
                #if os(iOS)
                discard(url)
                #endif
            }
        }
    }

    #if os(iOS)
    private func discard(_ url: URL) { try? FileManager.default.removeItem(at: url.deletingLastPathComponent()) }
    #endif
}

/// The password of a backup, what is in it, and then restoring it.
struct RestoreSheet: View {
    let model: AppModel
    let source: BackupSource
    @Environment(\.dismiss) private var dismiss
    @State private var password = ""
    @State private var phase = Phase.asking
    @State private var work = BackupWork()
    @State private var copy: URL?
    @FocusState private var focused: Bool

    private enum Phase {
        case asking, wrongPassword, checking, restoring
        case checked(CheckedBackup)
        case done(RestoreResult)
        case failed(String)
    }

    var body: some View {
        BackupForm(title: "Restore", canCancel: !isOver) {
            switch phase {
            case .asking, .wrongPassword: question
            case .checking: BackupProgress(title: "Checking…", value: work.progress)
            case .checked(let backup): summary(backup.summary)
            case .restoring: BackupProgress(title: "Restoring…", value: work.progress)
            case .done(let result):
                BackupMessage(text: String(localized: "Restored: \(String(result.added)) · Already here: \(String(result.known))"), tone: .good)
            case .failed(let text): BackupMessage(text: text, tone: .bad)
            }
        } buttons: {
            ToolbarItem(placement: .confirmationAction) {
                switch phase {
                case .asking, .wrongPassword, .checking:
                    Button("Unlock", action: check).disabled(password.isEmpty || isRunning || copy == nil).accessibilityIdentifier("restore.unlock")
                case .checked(let backup): Button("Restore") { restore(backup) }.accessibilityIdentifier("restore.start")
                case .restoring: Button("Restore") {}.disabled(true)
                case .done, .failed: Button("Done") { dismiss() }.accessibilityIdentifier("restore.done")
                }
            }
        } cancel: {
            work.stop()
            dismiss()
        }
        .interactiveDismissDisabled(isRunning)
        .task { await open() }
        .onDisappear { if let copy { Self.discard(copy) } }
    }

    private var isRunning: Bool {
        switch phase {
        case .checking, .restoring: return true
        default: return false
        }
    }

    private var isOver: Bool {
        switch phase {
        case .done, .failed: return true
        default: return false
        }
    }

    private var question: some View {
        Section {
            SecureField("Password", text: $password)
                .focused($focused)
                .onSubmit(check)
                .accessibilityIdentifier("restore.password")
        } header: {
            Text("Enter the password of this backup.").textCase(nil)
        } footer: {
            if case .wrongPassword = phase {
                Text("That password isn’t right.").foregroundStyle(.red).accessibilityIdentifier("restore.wrongPassword")
            }
        }
        .onAppear { focused = true }
    }

    private func summary(_ summary: BackupSummary) -> some View {
        Section {
            VStack(alignment: .leading, spacing: 4) {
                Text("Backup from \(Date(timeIntervalSince1970: Double(summary.created) / 1000).formatted(date: .long, time: .shortened))").font(.headline)
                Text("Items: \(String(summary.clips)) · Pinned: \(String(summary.pinned))").foregroundStyle(.secondary)
            }
            .padding(.vertical, 2)
            .accessibilityElement(children: .combine)
            .accessibilityIdentifier("restore.summary")
        } footer: {
            Text("Restored items stay on this device. Pinned ones go to your other devices too.")
        }
    }

    /// Works on a copy of its own: the file is read twice, and access to the original may end in between.
    private func open() async {
        guard copy == nil else { return }
        let url = source.url
        let made = await Task.detached(priority: .userInitiated) { () -> URL? in
            let access = url.startAccessingSecurityScopedResource()
            defer { if access { url.stopAccessingSecurityScopedResource() } }
            let folder = FileManager.default.temporaryDirectory.appendingPathComponent("nearclip-backup/" + UUID().uuidString, isDirectory: true)
            let copy = folder.appendingPathComponent("backup.nearclip")
            var coordination: NSError?, copied = false
            NSFileCoordinator().coordinate(readingItemAt: url, options: .withoutChanges, error: &coordination) { url in
                try? FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
                copied = (try? FileManager.default.copyItem(at: url, to: copy)) != nil
            }
            // Other apps hand over their files in a folder that nobody else tidies up.
            if url.deletingLastPathComponent().lastPathComponent == "Inbox" { try? FileManager.default.removeItem(at: url) }
            if !copied { Self.discard(copy) }
            return copied ? copy : nil
        }.value
        guard !Task.isCancelled else {
            // The sheet was closed before the copy was there.
            if let made { Self.discard(made) }
            return
        }
        copy = made
        if made == nil { phase = .failed(String(localized: "Couldn’t open the file.")) }
    }

    nonisolated private static func discard(_ copy: URL) { try? FileManager.default.removeItem(at: copy.deletingLastPathComponent()) }

    private func check() {
        guard let copy, !password.isEmpty, !isRunning else { return }
        phase = .checking
        let node = model.node, password = password
        work.run { try node.readBackup(from: copy, password: password, progress: $0) } done: { result in
            switch result {
            case .success(let backup): phase = .checked(backup)
            case .failure(BackupError.password): phase = .wrongPassword
            case .failure(let error): phase = .failed(Self.text(error))
            }
        }
    }

    private func restore(_ backup: CheckedBackup) {
        phase = .restoring
        let node = model.node
        work.run { try node.restoreBackup(backup, progress: $0) } done: { result in
            switch result {
            case .success(let done): phase = .done(done)
            case .failure(let error): phase = .failed(Self.text(error))
            }
        }
    }

    private static func text(_ error: Error) -> String {
        switch error as? BackupError {
        case .format?: return String(localized: "This isn’t a Nearclip backup.")
        case .version?: return String(localized: "This backup comes from a newer Nearclip. Update the app first.")
        default: return String(localized: "The file is damaged or incomplete. Nothing was restored.")
        }
    }
}
