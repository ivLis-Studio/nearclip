package studio.ivlis.nearclip

import android.Manifest
import android.content.ContentResolver
import android.content.Context
import android.content.ContextWrapper
import android.content.SharedPreferences
import android.content.pm.ProviderInfo
import android.database.Cursor
import android.database.MatrixCursor
import android.net.Uri
import android.os.CancellationSignal
import android.os.ParcelFileDescriptor
import android.provider.DocumentsContract
import android.provider.DocumentsContract.Document
import android.provider.DocumentsProvider
import android.webkit.MimeTypeMap
import java.io.File
import java.io.FileNotFoundException

/**
 * A folder as the document provider of the phone's storage, or of a cloud with another [authority], shows it. It is in a directory
 * of the test, and the system knows nothing of it.
 */
class TestFolder(context: Context, val root: File, private val authority: String = LOCAL) : DocumentsProvider() {
    /** Files can still be made, but nothing can be written to them. */
    @Volatile var full = false
    /** Nothing can be opened for writing. */
    @Volatile var locked = false
    /** Names it does not take. */
    @Volatile var refuses: (String) -> Boolean = { false }
    /** The names files were made with. */
    val made = ArrayList<String>()

    val tree: Uri = DocumentsContract.buildTreeDocumentUri(authority, ROOT)

    init {
        root.mkdirs()
        attachInfo(context, ProviderInfo().also {
            it.authority = authority
            it.exported = true
            it.grantUriPermissions = true
            it.readPermission = Manifest.permission.MANAGE_DOCUMENTS
            it.writePermission = Manifest.permission.MANAGE_DOCUMENTS
        })
    }

    fun document(name: String): Uri = DocumentsContract.buildDocumentUriUsingTree(tree, "$ROOT/$name")

    fun names(): Set<String> = root.list().orEmpty().toSet()

    private fun file(id: String) = if (id == ROOT) root else File(root, id.removePrefix("$ROOT/"))

    /** "Report (1).pdf" when there is a Report.pdf, as Android does it. */
    private fun free(name: String): File = generateSequence(0) { it + 1 }
        .map { n -> File(root, if (n == 0) name else name.substringBeforeLast('.') + " ($n)." + name.substringAfterLast('.')) }.first { !it.exists() }

    override fun onCreate() = true
    override fun queryRoots(projection: Array<out String>?): Cursor = MatrixCursor(emptyArray())
    override fun queryChildDocuments(parentDocumentId: String, projection: Array<out String>?, sortOrder: String?): Cursor = MatrixCursor(emptyArray())
    override fun isChildDocument(parentDocumentId: String, documentId: String) = documentId.startsWith("$parentDocumentId/")

    override fun queryDocument(documentId: String, projection: Array<out String>?): Cursor {
        val file = file(documentId).takeIf { it.exists() } ?: throw FileNotFoundException()
        return MatrixCursor(arrayOf(Document.COLUMN_DOCUMENT_ID, Document.COLUMN_DISPLAY_NAME, Document.COLUMN_MIME_TYPE)).apply {
            addRow(arrayOf(documentId, file.name, if (file.isDirectory) Document.MIME_TYPE_DIR else MimeTypeMap.getSingleton().getMimeTypeFromExtension(file.extension) ?: "application/octet-stream"))
        }
    }

    override fun createDocument(parentDocumentId: String, mimeType: String, displayName: String): String {
        if (!root.isDirectory || refuses(displayName)) throw FileNotFoundException()
        made.add(displayName)
        return "$ROOT/" + free(displayName).apply { createNewFile() }.name
    }

    override fun renameDocument(documentId: String, displayName: String): String {
        val to = free(displayName)
        check(file(documentId).renameTo(to))
        return "$ROOT/" + to.name
    }

    override fun deleteDocument(documentId: String) {
        if (!file(documentId).delete()) throw FileNotFoundException()
    }

    override fun openDocument(documentId: String, mode: String, signal: CancellationSignal?): ParcelFileDescriptor {
        if (locked && mode != "r") throw FileNotFoundException()
        return ParcelFileDescriptor.open(file(documentId), if (full) ParcelFileDescriptor.MODE_READ_ONLY else ParcelFileDescriptor.parseMode(mode))
    }

    companion object {
        const val LOCAL = "com.android.externalstorage.documents"
        private const val ROOT = "root"
    }
}

/** What the runtime sees: the [folder] as the only document provider, and settings apart from those of the app. */
class TestContext(base: Context, private val folder: TestFolder) : ContextWrapper(base) {
    private val resolver = ContentResolver.wrap(folder)
    override fun getContentResolver(): ContentResolver = resolver
    override fun getSharedPreferences(name: String, mode: Int): SharedPreferences = super.getSharedPreferences("test.$name", mode)
}
