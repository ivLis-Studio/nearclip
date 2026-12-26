package studio.ivlis.nearclip.runtime

import android.os.Build
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.launch
import org.json.JSONObject

/**
 * A code or sensitive text on the clipboard that has to go at [due] (PROTOCOL §14.8), or something that was taken back ([isBack], §16.8). Nearclip's own [mark]
 * or the [stamp] tells later whether the clipboard still holds it; what was written in the background has no known timestamp.
 */
data class Secret(val mark: String?, val stamp: Long?, val due: Long, val isCode: Boolean, val isBack: Boolean = false) {
    /** Whether nothing was copied since. */
    fun isIn(clipboard: ClipboardBridge.Seen): Boolean = if (stamp != null) stamp == clipboard.stamp else mark != null && mark == clipboard.mark

    fun toJson(): String = JSONObject().put("mark", mark).put("stamp", stamp).put("due", due).put("isCode", isCode).put("isBack", isBack).toString()

    companion object {
        fun fromJson(json: String): Secret? = runCatching {
            val o = JSONObject(json)
            Secret(o.optString("mark").ifEmpty { null }, if (o.has("stamp")) o.getLong("stamp") else null, o.getLong("due"), o.getBoolean("isCode"), o.optBoolean("isBack"))
        }.getOrNull()
    }
}

/**
 * Takes codes and sensitive text off the clipboard again (PROTOCOL §14.8). Only a clipboard that has not changed since is cleared,
 * so Nearclip has to see it: with the focus, through Shizuku while instant capture listens, or at any time on Android 9 and
 * earlier. Otherwise it looks again when it can. What is due is kept over a restart.
 */
class ClipboardSweeper(
    private val clipboard: ClipboardBridge,
    private val capture: InstantCapture,
    private val settings: SettingsStore,
    /** Main thread, where everything here happens. */
    private val scope: CoroutineScope,
    private val onCleared: () -> Unit,
) {
    private var secret: Secret? = settings.clipboardSecret?.let(Secret::fromJson)
    private var job: Job? = null

    /** What the clipboard holds now has to go. */
    fun plan(next: Secret) {
        scope.launch { keep(next) }
    }

    /** Something else is on the clipboard. */
    fun forget() {
        scope.launch { keep(null) }
    }

    /** The same was copied again, or another app put it back: its time starts over. */
    fun copiedAgain(stamp: Long) {
        scope.launch {
            secret?.let { keep(it.copy(mark = null, stamp = stamp, due = if (it.isCode || it.isBack) it.due else stamp + SENSITIVE_MS)) }
        }
    }

    /** Nearclip may see the clipboard now: what is due goes at once, the rest at its time. */
    fun look() {
        job?.cancel()
        val current = secret ?: return
        // A clock that was turned back must not make it stay.
        val due = minOf(current.due, System.currentTimeMillis() + LONGEST_MS)
        job = scope.launch {
            // The delay stands still while the phone sleeps, so look at the clock again.
            while (System.currentTimeMillis() < due) delay(due - System.currentTimeMillis())
            while (!sweep(current)) {
                // Locked, or in the background without Shizuku.
                if (Build.VERSION.SDK_INT >= 29) capture.status.first { it.listening }
                delay(RETRY_MS)
            }
        }
    }

    private fun keep(next: Secret?) {
        if (next == secret) return
        secret = next
        settings.clipboardSecret = next?.toJson()
        look()
    }

    /** False while Nearclip cannot see the clipboard. */
    private suspend fun sweep(due: Secret): Boolean {
        if (due.isCode || due.isBack || settings.value.clearsSensitive) {
            val seen = clipboard.seen() ?: capture.seen() ?: return false
            if (due.isIn(seen)) {
                clipboard.clear()
                onCleared()
            }
        }
        keep(null)
        return true
    }

    companion object {
        /** How long sensitive text stays on the clipboard. */
        const val SENSITIVE_MS = 3 * 60_000L
        /** A code expires after 3 minutes, and the clock of the phone it came from may be a minute ahead. */
        private const val LONGEST_MS = 4 * 60_000L
        private const val RETRY_MS = 30_000L
    }
}
