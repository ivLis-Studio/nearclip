package studio.ivlis.nearclip.runtime

import android.content.Context
import android.database.Cursor
import android.database.MatrixCursor
import android.net.Uri
import android.os.ParcelFileDescriptor
import android.provider.OpenableColumns
import android.webkit.MimeTypeMap
import androidx.core.content.FileProvider
import java.io.FileNotFoundException
import java.util.UUID
import java.io.File
import studio.ivlis.nearclip.core.engine.FileTransfer
import studio.ivlis.nearclip.core.store.FileStore

/** Restores a readable view of an encrypted image when another app opens a clipboard URI after a restart.
 * Also preserves pre-1.2 clipboard URIs pointing at blobs, which are now encrypted on disk.
 * Received files dragged out of Nearclip (DESIGN §7.1) are decrypted while they are read, never stored in the clear.
 */
class ClipFileProvider : FileProvider() {
    // Reading a clipboard image must not start networking or disturb an in-flight engine transfer.
    private val store by lazy {
        FileStore(File(requireNotNull(context).filesDir, "nearclip"), KeystoreKeyProtector(), cleanTemps = false, migrateBlobs = false)
    }
    private fun readableUri(uri: Uri): Uri {
        val parts = uri.pathSegments
        if (parts.size != 2 || parts[0] !in setOf("blobs", "previews")) return uri
        val name = parts[1]
        if (!name.endsWith(".png") && !name.endsWith(".jpg")) return uri
        val id = name.substringBeforeLast('.')
        if (id.length != 36 || runCatching { UUID.fromString(id) }.isFailure) return uri
        val context = context ?: return uri
        if (!store.hasFile(name)) throw FileNotFoundException("Image no longer in history")
        val file = store.file(name)
        if (!file.isFile) throw FileNotFoundException("Image unavailable")
        return getUriForFile(context, context.packageName + ".files", file)
    }
    override fun openFile(uri: Uri, mode: String): ParcelFileDescriptor {
        if (mode != "r") throw FileNotFoundException("Clipboard images are read-only")
        received(uri)?.let { return openReceived(it) }
        return super.openFile(readableUri(uri), mode) ?: throw FileNotFoundException("Image unavailable")
    }
    override fun query(uri: Uri, projection: Array<out String>?, selection: String?, selectionArgs: Array<out String>?, sortOrder: String?): Cursor {
        received(uri)?.let { item ->
            val columns = projection ?: arrayOf(OpenableColumns.DISPLAY_NAME, OpenableColumns.SIZE)
            return MatrixCursor(columns, 1).apply {
                addRow(columns.map { c -> when (c) { OpenableColumns.DISPLAY_NAME -> item.name; OpenableColumns.SIZE -> item.size; else -> null } })
            }
        }
        return super.query(readableUri(uri), projection, selection, selectionArgs, sortOrder)
    }
    override fun getType(uri: Uri): String? {
        received(uri)?.let { return mimeOf(it.name) }
        return super.getType(uri)
    }

    /** content://…/received/<id>/<name> of a file in the received-files library. */
    private fun received(uri: Uri): FileTransfer? {
        val parts = uri.pathSegments
        if (parts.size != 3 || parts[0] != RECEIVED) return null
        val context = context ?: return null
        return Nearclip.get(context).engine.state.value.fileTransfers.firstOrNull { it.id == parts[1] && it.inLibrary }
    }

    private fun openReceived(item: FileTransfer): ParcelFileDescriptor {
        val engine = Nearclip.get(requireNotNull(context)).engine
        val (read, write) = ParcelFileDescriptor.createReliablePipe()
        Thread({
            val out = ParcelFileDescriptor.AutoCloseOutputStream(write)
            try {
                engine.exportReceivedFile(item.id, out)
                out.close()
            } catch (e: Exception) {
                // The reader gets an error instead of a silently shortened file.
                runCatching { write.closeWithError(e.message ?: "export failed") }
            }
        }, "nearclip-drag-export").start()
        return read
    }

    companion object {
        private const val RECEIVED = "received"

        fun receivedUri(context: Context, item: FileTransfer): Uri = Uri.Builder().scheme("content")
            .authority(context.packageName + ".files").appendPath(RECEIVED).appendPath(item.id).appendPath(item.name).build()

        fun mimeOf(name: String): String =
            MimeTypeMap.getSingleton().getMimeTypeFromExtension(name.substringAfterLast('.', "").lowercase()) ?: "application/octet-stream"
    }
}
