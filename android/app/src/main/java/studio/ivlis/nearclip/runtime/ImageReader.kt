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
 * Looks into the images of the history by itself, for their text (DESIGN §8.6) or QR codes (§9.8): newest first, one at a time,
 * only while Nearclip is in front and not in battery saver. Each time it comes to the front, at most the 30 newest images without
 * a result are read, and those that arrive meanwhile.
 */
class ImageReader(
    private val context: Context,
    private val engine: NearclipEngine,
    private val scope: CoroutineScope,
    /** A new image waits this long, because its result may still come from another device. */
    private val settleMs: Long,
    private val isUnread: (Clip, EngineSnapshot) -> Boolean,
    /** Reads one image and stores the result. */
    private val read: suspend (Clip) -> Unit,
) {
    private var job: Job? = null

    fun setActive(on: Boolean) {
        if (on == (job != null)) return
        job?.cancel()
        job = if (on) scope.launch(Dispatchers.Default) { readImages() } else null
    }

    private suspend fun CoroutineScope.readImages() {
        // Opening Nearclip, sending and catching up come first.
        delay(START_MS)
        engine.state.first { !it.isReading }
        val since = System.currentTimeMillis()
        fun unread(snap: EngineSnapshot) = snap.history.asSequence().filter { it.isImage && isUnread(it, snap) }
        val older = unread(engine.state.value).take(LIMIT).map { it.id }.toSet()
        val tried = HashSet<String>()
        fun next(snap: EngineSnapshot) = unread(snap).firstOrNull { it.id !in tried && (it.id in older || it.receivedAt >= since) }
        while (isActive) {
            val image = next(engine.state.first { next(it) != null }) ?: continue
            val wait = image.receivedAt + settleMs - System.currentTimeMillis()
            if (wait in 1..settleMs) {
                delay(wait)
                continue
            }
            if (context.getSystemService(PowerManager::class.java)?.isPowerSaveMode == true) {
                delay(SAVER_MS)
                continue
            }
            tried.add(image.id)
            // An image that was started is finished: a short visit should not leave the same one unread every time.
            withContext(NonCancellable) { read(image) }
        }
    }

    private companion object {
        const val LIMIT = 30
        const val START_MS = 3_000L
        const val SAVER_MS = 60_000L
    }
}
