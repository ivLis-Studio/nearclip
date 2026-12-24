package studio.ivlis.nearclip.runtime

import android.content.Context
import android.content.Intent
import android.database.Cursor
import android.net.Uri
import android.os.ParcelFileDescriptor
import android.provider.DocumentsContract
import android.provider.DocumentsContract.Document
import android.system.ErrnoException
import android.system.Os
import android.system.OsConstants
import androidx.core.net.toUri
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.combine
import kotlinx.coroutines.flow.distinctUntilChanged
import kotlinx.coroutines.launch
import studio.ivlis.nearclip.core.engine.EngineSnapshot
import studio.ivlis.nearclip.core.engine.FileTransfer
import studio.ivlis.nearclip.core.engine.NearclipEngine
import java.io.FileDescriptor
import java.io.IOException
import java.util.concurrent.ConcurrentHashMap

/** The folder the user chose for received files (DESIGN §9.13). What was complete before [since] stays in Nearclip. */
data class FilesFolder(val uri: String, val name: String, val since: Long)

/** Returns when a file is on the disk. A document provider may have handed out a pipe, which is on none. */
internal fun syncFile(file: FileDescriptor) {
    try { Os.fsync(file) } catch (e: ErrnoException) { if (e.errno != OsConstants.EINVAL) throw IOException(e) }
}

/**
 * Puts received files into the folder the user chose (DESIGN §9.13). Which files still have to go there follows from the transfer
 * list and the setting, so a restart or a folder that was away for a while loses nothing. Nearclip deletes its own copy only
 * after the whole file is on the disk.
 */
class ReceivedFiles(private val context: Context, private val engine: NearclipEngine, private val settings: SettingsStore, private val scope: CoroutineScope) {
    private val resolver get() = context.contentResolver
    private val wake = Channel<Unit>(Channel.CONFLATED)
    /** Files this folder does not take although it takes others, a very large one on a memory card for example. They stay in Nearclip. */
    private val refused: MutableSet<String> = ConcurrentHashMap.newKeySet()

    private val _failing = MutableStateFlow(false)
    /** Nothing can be written to the folder: new files stay in Nearclip until it works again. */
    val failing: StateFlow<Boolean> = _failing.asStateFlow()

    init {
        scope.launch(Dispatchers.IO) {
            // Nearclip ended while it wrote this one. It is still in the transfer list and gets written again.
            settings.unfinishedFile?.let { delete(it.toUri()) }
            settings.unfinishedFile = null
            for (signal in wake) saveAll()
        }
        scope.launch {
            combine(engine.state, settings.state) { snap, s -> s.filesFolder to waiting(snap, s.filesFolder).map { it.id }.toSet() }
                .distinctUntilChanged().collect { retry() }
        }
    }

    /** Also when Nearclip comes to the front: the folder may be back. */
    fun retry() {
        wake.trySend(Unit)
    }

    /** Uses the folder from the system's dialog, or keeps files in Nearclip (null). */
    fun choose(tree: Uri?) {
        scope.launch(Dispatchers.IO) {
            val folder = tree?.let {
                runCatching { resolver.takePersistableUriPermission(it, ACCESS) }
                FilesFolder(it.toString(), nameOf(it), System.currentTimeMillis())
            }
            refused.clear()
            settings.update { it.copy(filesFolder = folder) }
            releaseUnused()
        }
    }

    private fun waiting(snap: EngineSnapshot, folder: FilesFolder?): List<FileTransfer> =
        if (folder == null) emptyList() else snap.fileTransfers.filter { it.inLibrary && it.completedAt >= folder.since }

    private fun saveAll() {
        val folder = settings.value.filesFolder
        val files = waiting(engine.state.value, folder).filter { it.id !in refused }.sortedBy { it.completedAt }
        if (folder == null || files.isEmpty()) {
            // A provider in the cloud may just be offline, a folder on the phone is gone.
            _failing.value = folder != null && (_failing.value || folder.uri.toUri().authority == LOCAL_FILES) && !exists(folder)
            return
        }
        val failed = files.filterNot { save(it, folder) }
        val works = failed.size < files.size
        if (works) refused.addAll(failed.map { it.id })
        _failing.value = !works
    }

    private fun save(item: FileTransfer, folder: FilesFolder): Boolean = try {
        engine.markFileSaved(item.id, write(item, folder.uri.toUri()).toString(), folder.name)
        true
    } catch (e: Exception) {
        engine.log("cannot save a received file: ${e.message ?: e.javaClass.simpleName}")
        false
    }

    /**
     * On the phone's own storage a file has another name until it is complete, so that nobody opens half of it. The document provider
     * finds a free name, there and everywhere else: nothing is overwritten.
     */
    private fun write(item: FileTransfer, tree: Uri): Uri {
        val folder = documentOf(tree)
        val local = tree.authority == LOCAL_FILES
        val document = (if (local) DocumentsContract.createDocument(resolver, folder, BINARY, item.name + ".part")
            else DocumentsContract.createDocument(resolver, folder, ClipFileProvider.mimeOf(item.name), item.name)) ?: throw IOException("the folder takes no files")
        settings.unfinishedFile = document.toString()
        try {
            val file = resolver.openFileDescriptor(document, "w") ?: throw IOException("no file")
            ParcelFileDescriptor.AutoCloseOutputStream(file).use { out ->
                // Every try would fill up the last of the storage first.
                if (!hasRoom(out.fd, item.size)) throw IOException("not enough storage")
                engine.exportReceivedFile(item.id, out)
                syncFile(out.fd)
            }
            if (!local) return document
            return DocumentsContract.renameDocument(resolver, document, item.name) ?: throw IOException("the file kept its first name")
        } catch (e: Exception) {
            delete(document)
            throw e
        } finally {
            settings.unfinishedFile = null
        }
    }

    /** Whether [size] bytes fit, as far as the system can tell: a pipe into a cloud is on no disk. */
    private fun hasRoom(file: FileDescriptor, size: Long): Boolean =
        runCatching { Os.fstatvfs(file).let { it.f_blocks == 0L || it.f_bavail * it.f_frsize > size } }.getOrDefault(true)

    private fun delete(document: Uri) {
        runCatching { DocumentsContract.deleteDocument(resolver, document) }
    }

    private fun documentOf(tree: Uri): Uri = DocumentsContract.buildDocumentUriUsingTree(tree, DocumentsContract.getTreeDocumentId(tree))

    private fun <T> query(tree: Uri, read: (Cursor) -> T): T? = runCatching {
        resolver.query(documentOf(tree), arrayOf(Document.COLUMN_DISPLAY_NAME), null, null, null)?.use { if (it.moveToFirst()) read(it) else null }
    }.getOrNull()

    private fun exists(folder: FilesFolder): Boolean = query(folder.uri.toUri()) { true } == true

    /** "Nearclip", or what the id of the folder ends with ("primary:Download/Nearclip"). */
    private fun nameOf(tree: Uri): String = query(tree) { it.getString(0) }?.takeIf { it.isNotBlank() }
        ?: DocumentsContract.getTreeDocumentId(tree).substringAfterLast('/').substringAfterLast(':')

    /** Android keeps the permission for a folder over restarts. One that neither the setting nor a row in the transfer list needs any more is given back. */
    private fun releaseUnused() {
        val used = listOfNotNull(settings.value.filesFolder?.uri) + engine.state.value.fileTransfers.mapNotNull { it.savedTo }
        for (permission in resolver.persistedUriPermissions.filter { DocumentsContract.isTreeUri(it.uri) }) {
            val uri = permission.uri.toString()
            if (used.none { it == uri || it.startsWith("$uri/") }) runCatching { resolver.releasePersistableUriPermission(permission.uri, ACCESS) }
        }
    }

    private companion object {
        const val ACCESS = Intent.FLAG_GRANT_READ_URI_PERMISSION or Intent.FLAG_GRANT_WRITE_URI_PERMISSION
        const val LOCAL_FILES = "com.android.externalstorage.documents"
        const val BINARY = "application/octet-stream"
    }
}
