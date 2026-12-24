package studio.ivlis.nearclip.runtime

import android.graphics.Bitmap
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import org.json.JSONObject
import studio.ivlis.nearclip.core.model.Clip
import studio.ivlis.nearclip.core.store.Store
import java.io.File

/**
 * What the QR codes in image items say (DESIGN §9.8). It stays on this device, in an encrypted document next to the history, and
 * goes when the last item with the picture goes.
 */
class QrCodes(private val store: Store) {
    private val _found = MutableStateFlow(load())
    /** By the picture's SHA-256: the content of its code, "" when it was looked at and has none. */
    val found: StateFlow<Map<String, String>> = _found.asStateFlow()
    private val changing = Mutex()

    fun isUnread(clip: Clip): Boolean = clip.sha != null && clip.sha !in found.value

    /** Looks for a code in the picture of [clip]. One that cannot be read is tried again the next time. */
    suspend fun read(clip: Clip, picture: File) {
        val sha = clip.sha ?: return
        val bitmap = ImageTools.decode(picture, QrFinder.MAX_SIDE, Bitmap.Config.RGB_565) ?: return
        val content = QrFinder.find(bitmap).orEmpty()
        bitmap.recycle()
        change { it + (sha to content) }
    }

    /** Forgets the pictures that are not in the history any more. */
    suspend fun keepOnly(pictures: Set<String>) {
        if (!pictures.containsAll(found.value.keys)) change { all -> all.filterKeys { it in pictures } }
    }

    private suspend fun change(edit: (Map<String, String>) -> Map<String, String>) = withContext(Dispatchers.IO) {
        changing.withLock {
            val next = edit(found.value)
            _found.value = next
            store.write(DOCUMENT, JSONObject(next).toString())
        }
    }

    private fun load(): Map<String, String> = runCatching {
        val saved = JSONObject(store.read(DOCUMENT) ?: return emptyMap())
        saved.keys().asSequence().associateWith { saved.getString(it) }
    }.getOrDefault(emptyMap())

    private companion object {
        const val DOCUMENT = "qr-codes"
    }
}
