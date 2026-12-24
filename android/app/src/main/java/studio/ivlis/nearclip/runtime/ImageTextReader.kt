package studio.ivlis.nearclip.runtime

import android.content.Context
import android.os.PowerManager
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import studio.ivlis.nearclip.core.engine.EngineSnapshot
import studio.ivlis.nearclip.core.engine.NearclipEngine
import studio.ivlis.nearclip.core.model.Clip

/**
 * Reads the text of images in the history, so that search finds it (DESIGN §8.6, PROTOCOL §13.4): newest first, one at a
 * time, only while Nearclip is in front and not in battery saver. Each time it comes to the front, at most the 30 newest
 * images without a result are read, and those that arrive meanwhile.
 */
class ImageTextReader(private val context: Context, private val engine: NearclipEngine, private val scope: CoroutineScope) {
    private var job: Job? = null

    fun setActive(on: Boolean) {
        if (on == (job != null)) return
        job?.cancel()
        job = if (on) scope.launch(Dispatchers.Default) { readImages() } else null
    }

    private suspend fun CoroutineScope.readImages() {
        // Opening Nearclip, sending and catching up come first.
        delay(START_MS)
        val since = System.currentTimeMillis()
        val older = engine.imagesWithoutText(LIMIT).map { it.id }.toSet()
        val tried = HashSet<String>()
        fun due(c: Clip) = c.id !in tried && (c.id in older || c.receivedAt >= since)
        fun waiting(snap: EngineSnapshot) = snap.history.filter { it.isImage && it.imageText == null && it.groupId == snap.groupId && due(it) }.map { it.id }
        while (isActive) {
            val seen = waiting(engine.state.value)
            val next = engine.imagesWithoutText(LIMIT).firstOrNull(::due)
            if (next == null) {
                engine.state.first { waiting(it) != seen }
                continue
            }
            // Another device may be reading a new image already, and its result comes here as well.
            val wait = next.receivedAt + SETTLE_MS - System.currentTimeMillis()
            if (wait in 1..SETTLE_MS) {
                delay(wait)
                continue
            }
            if (context.getSystemService(PowerManager::class.java)?.isPowerSaveMode == true) {
                delay(SAVER_MS)
                continue
            }
            tried.add(next.id)
            // An image that was started is finished: a short visit should not leave the same one unread every time.
            withContext(NonCancellable) { textOf(next)?.let { engine.storeImageText(it, next.id) } }
        }
    }

    private suspend fun textOf(clip: Clip): String? {
        // The same picture copied again says the same.
        engine.state.value.history.firstOrNull { it.sha == clip.sha && it.imageText != null }?.let { return it.imageText }
        val file = engine.blobFile(clip).takeIf { it.isFile } ?: return null
        return Ocr.recognizeQuietly(context, file)?.let { Ocr.lines(it).joinToString("\n") }
    }

    private companion object {
        const val LIMIT = 30
        const val START_MS = 3_000L
        const val SETTLE_MS = 8_000L
        const val SAVER_MS = 60_000L
    }
}
